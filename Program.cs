using System.Globalization;
using Npgsql;
using Telegram.Bot;
using Telegram.Bot.Polling;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.InlineQueryResults;
using Telegram.Bot.Types.ReplyMarkups;

ReplyKeyboardMarkup mainMenu = new(
[
  ["Поиск", "Мой Дневник"],
  ["Мои данные"]
])
{
  ResizeKeyboard = true
};
ReplyKeyboardMarkup cancelKeyboard = new(new[] { new[] { new KeyboardButton("Отменить") } })
{
  ResizeKeyboard = true,
  OneTimeKeyboard = true
};

string? connectionString = Environment.GetEnvironmentVariable("DATABASE_CONNECTION_STRING");
if (string.IsNullOrWhiteSpace(connectionString))
  throw new InvalidOperationException("Set DATABASE_CONNECTION_STRING before starting the application.");

await using var dataSource = NpgsqlDataSource.Create(connectionString);
var database = new DatabaseService(dataSource);
await database.InitializeAsync();

string? botToken = Environment.GetEnvironmentVariable("TELEGRAM_BOT_TOKEN");
if (string.IsNullOrWhiteSpace(botToken))
  throw new InvalidOperationException("Set TELEGRAM_BOT_TOKEN before starting the bot.");

var userService = new UserService(dataSource);
var productService = new ProductService(dataSource);
var diaryService = new DiaryService(dataSource);
var stateService = new UserStateService();
var addDataService = new UserAddDataService();

using var cts = new CancellationTokenSource();
var bot = new TelegramBotClient(botToken, cancellationToken: cts.Token);
var me = await bot.GetMe();

bot.OnError += OnError;
bot.OnMessage += OnMessage;
bot.OnUpdate += OnUpdate;

Console.WriteLine($"@{me.Username} is running... Press Enter to terminate.");
Console.ReadLine();
cts.Cancel();

async Task OnError(Exception exception, HandleErrorSource source)
{
  Console.Error.WriteLine($"Telegram handler error ({source}): {exception}");
  await Task.CompletedTask;
}

async Task OnMessage(Message message, UpdateType updateType)
{
  try
  {
    await HandleMessageAsync(message, updateType);
  }
  catch (NpgsqlException exception)
  {
    Console.Error.WriteLine($"Database error while handling a user message: {exception}");
    await bot.SendMessage(message.Chat.Id, "Не удалось выполнить операцию с данными. Попробуйте позже.");
  }
}

async Task HandleMessageAsync(Message message, UpdateType updateType)
{
  if (message.From is null || message.Text is null)
    return;

  long userId = message.From.Id;
  string text = message.Text.Trim();

  if (text == "Отменить" && stateService.GetState(userId) == UserState.WaitingForDiaryEntryAmount)
  {
    await RestoreDiaryMessageAsync(userId);
    return;
  }

  if (text is "/start" or "Отменить")
  {
    stateService.RemoveState(userId);
    addDataService.RemoveRecord(userId);
    await bot.SendMessage(message.Chat.Id,
      $"Привет! Это бот для учёта питания @{me.Username}. Используй кнопки меню.",
      replyMarkup: mainMenu);
    return;
  }

  if (text == "Поиск")
  {
    await StartProductSearchAsync(message.Chat.Id, userId);
    return;
  }

  if (text == "Мой Дневник")
  {
    stateService.SetState(userId, UserState.None);
    stateService.SetDiaryDate(userId, DateOnly.FromDateTime(DateTime.Today));
    stateService.SetShowMicronutrients(userId, false);
    await SendDiaryAsync(message.Chat.Id, userId);
    return;
  }

  if (text == "Мои данные")
  {
    stateService.SetState(userId, UserState.None);
    await SendProfileAsync(message.Chat.Id, userId);
    return;
  }

  switch (stateService.GetState(userId))
  {
    case UserState.WaitingForAddData:
      await HandleProfileInputAsync(message.Chat.Id, userId, text);
      break;
    case UserState.WaitingForHeight:
      if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int height) &&
          height is >= 50 and <= 300)
      {
        var user = await userService.GetUserAsync(userId);
        await userService.SaveProfileAsync(new User(
          user.Id, height, user.Weight, user.BirthDate, user.Gender, user.ActivityLevel, user.WeightGoal));
        stateService.RemoveState(userId);
        await bot.SendMessage(message.Chat.Id, "Рост обновлён.", replyMarkup: mainMenu);
      }
      else
      {
        await bot.SendMessage(message.Chat.Id, "Введите рост целым числом от 50 до 300 см.", replyMarkup: cancelKeyboard);
      }
      break;
    case UserState.WaitingForWeight:
      if (TryParseDecimal(text, out decimal weight) && weight is > 0 and <= 500)
      {
        var user = await userService.GetUserAsync(userId);
        await userService.SaveProfileAsync(new User(
          user.Id, user.Height, weight, user.BirthDate, user.Gender, user.ActivityLevel, user.WeightGoal));
        stateService.RemoveState(userId);
        await bot.SendMessage(message.Chat.Id, "Вес обновлён.", replyMarkup: mainMenu);
      }
      else
      {
        await bot.SendMessage(message.Chat.Id, "Введите вес больше 0 и не больше 500 кг.", replyMarkup: cancelKeyboard);
      }
      break;
    case UserState.WaitingForBirthDate:
      if (TryParseBirthDate(text, out DateOnly birthDate))
      {
        var user = await userService.GetUserAsync(userId);
        await userService.SaveProfileAsync(new User(
          user.Id, user.Height, user.Weight, birthDate, user.Gender, user.ActivityLevel, user.WeightGoal));
        stateService.RemoveState(userId);
        await bot.SendMessage(message.Chat.Id, "Дата рождения обновлена.", replyMarkup: mainMenu);
      }
      else
      {
        await bot.SendMessage(message.Chat.Id, "Введите дату в формате дд.ММ.гггг, например 10.06.2006. Дата не может быть в будущем.", replyMarkup: cancelKeyboard);
      }
      break;
    case UserState.WaitingForProductAmount:
      if (TryParseDecimal(text, out decimal amount) && amount is > 0 and <= 100000)
      {
        stateService.SetAmount(userId, amount);
        stateService.SetState(userId, UserState.WaitingForMealType);
        await bot.SendMessage(message.Chat.Id, "Выберите приём пищи:", replyMarkup: MealReplyKeyboard());
      }
      else
      {
        await bot.SendMessage(message.Chat.Id, "Введите массу больше 0 и не больше 100000 г.", replyMarkup: cancelKeyboard);
      }
      break;
    case UserState.WaitingForGender:
      await SaveGenderFromTextAsync(message.Chat.Id, userId, text);
      break;
    case UserState.WaitingForMealType:
      string? mealType = ParseMealType(text);
      if (mealType is null)
      {
        await bot.SendMessage(message.Chat.Id, "Выберите приём пищи на кнопках ниже или нажмите «Отменить».", replyMarkup: MealReplyKeyboard());
        break;
      }

      await AddSelectedProductToDiaryAsync(message.Chat.Id, userId, mealType);
      break;
    case UserState.WaitingForDiaryDate:
      if (TryParseBirthDate(text, out DateOnly diaryDate))
      {
        stateService.SetDiaryDate(userId, diaryDate);
        stateService.SetShowMicronutrients(userId, false);
        stateService.SetState(userId, UserState.None);
        var diaryMessage = stateService.GetDiaryMessage(userId);
        await SendDiaryAsync(message.Chat.Id, userId, diaryMessage?.MessageId);
      }
      else
      {
        await bot.SendMessage(message.Chat.Id, "Введите дату в формате дд.ММ.гггг.", replyMarkup: cancelKeyboard);
      }
      break;
    case UserState.WaitingForDiaryEntryAmount:
      if (TryParseDecimal(text, out decimal updatedAmount) && updatedAmount is > 0 and <= 100000)
      {
        long? entryId = stateService.GetSelectedEntry(userId);
        bool updated = entryId.HasValue && await diaryService.UpdateAmountAsync(userId, entryId.Value, updatedAmount);
        stateService.SetState(userId, UserState.None);
        await bot.DeleteMessage(message.Chat.Id, message.MessageId);
        var diaryMessage = stateService.GetDiaryMessage(userId);
        if (updated && diaryMessage is not null)
          await SendDiaryAsync(diaryMessage.Value.ChatId, userId, diaryMessage.Value.MessageId);
        else if (diaryMessage is not null)
        {
          await bot.EditMessageText(
            diaryMessage.Value.ChatId,
            diaryMessage.Value.MessageId,
            "Запись не найдена или уже удалена.",
            replyMarkup: new InlineKeyboardMarkup(new[]
            {
              new[] { InlineKeyboardButton.WithCallbackData("Отменить", "entry:cancel") }
            }));
        }
      }
      else
      {
        var diaryMessage = stateService.GetDiaryMessage(userId);
        if (diaryMessage is not null)
          await bot.EditMessageText(
            diaryMessage.Value.ChatId,
            diaryMessage.Value.MessageId,
            "Введите массу больше 0 и не больше 100000 г.",
            replyMarkup: new InlineKeyboardMarkup(new[]
            {
              new[] { InlineKeyboardButton.WithCallbackData("Отменить", "entry:cancel") }
            }));
      }
      break;
  }
}

async Task HandleProfileInputAsync(long chatId, long userId, string text)
{
  var data = addDataService.GetDataUser(userId);
  switch (data.Step)
  {
    case AddDataUserStep.AddHeight:
      if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int height) &&
          height is >= 50 and <= 300)
      {
        addDataService.AddHeight(userId, height);
        await ContinueProfileSetupAsync(chatId, userId);
      }
      else
      {
        await bot.SendMessage(chatId, "Введите рост целым числом от 50 до 300 см.", replyMarkup: cancelKeyboard);
      }
      break;
    case AddDataUserStep.AddWeight:
      if (TryParseDecimal(text, out decimal weight) && weight is > 0 and <= 500)
      {
        addDataService.AddWeight(userId, weight);
        await ContinueProfileSetupAsync(chatId, userId);
      }
      else
      {
        await bot.SendMessage(chatId, "Введите вес больше 0 и не больше 500 кг.", replyMarkup: cancelKeyboard);
      }
      break;
    case AddDataUserStep.AddBirthDate:
      if (TryParseBirthDate(text, out DateOnly birthDate))
      {
        addDataService.AddBirthDate(userId, birthDate);
        await ContinueProfileSetupAsync(chatId, userId);
      }
      else
      {
        await bot.SendMessage(chatId, "Введите дату в формате дд.ММ.гггг, например 10.06.2006.", replyMarkup: cancelKeyboard);
      }
      break;
    case AddDataUserStep.AddGender:
      string? gender = ParseGender(text);
      if (gender is null && text != "Не указывать")
      {
        await bot.SendMessage(chatId, "Выберите мужской, женский или «Не указывать».",
          replyMarkup: GenderReplyKeyboard());
        break;
      }

      addDataService.AddGender(userId, gender);
      await ContinueProfileSetupAsync(chatId, userId);
      break;
  }
}

async Task ContinueProfileSetupAsync(long chatId, long userId)
{
  var data = addDataService.GetDataUser(userId);
  if (!data.Height.HasValue)
  {
    addDataService.SetStep(userId, AddDataUserStep.AddHeight);
    await bot.SendMessage(chatId, "Введите рост в сантиметрах (целое число).", replyMarkup: cancelKeyboard);
    return;
  }

  if (!data.Weight.HasValue)
  {
    addDataService.SetStep(userId, AddDataUserStep.AddWeight);
    await bot.SendMessage(chatId, "Введите вес в килограммах (например, 70,5).", replyMarkup: cancelKeyboard);
    return;
  }

  if (!data.BirthDate.HasValue)
  {
    addDataService.SetStep(userId, AddDataUserStep.AddBirthDate);
    await bot.SendMessage(chatId, "Введите дату рождения в формате дд.ММ.гггг, например 10.06.2006.", replyMarkup: cancelKeyboard);
    return;
  }

  if (!data.GenderSelected)
  {
    addDataService.SetStep(userId, AddDataUserStep.AddGender);
    await bot.SendMessage(chatId, "Выберите пол для расчёта нормы или «Не указывать».",
      replyMarkup: GenderReplyKeyboard());
    return;
  }

  if (data.ActivityLevel is null)
  {
    addDataService.SetStep(userId, AddDataUserStep.AddActivityLevel);
    await bot.SendMessage(chatId, "Выберите уровень физической активности:",
      replyMarkup: ActivityKeyboard());
    return;
  }

  if (data.WeightGoal is null)
  {
    addDataService.SetStep(userId, AddDataUserStep.AddWeightGoal);
    int? age = new User(userId, data.Height, data.Weight, data.BirthDate, data.Gender).Age;
    await bot.SendMessage(chatId, age <= 18
      ? "Для пользователей до 19 лет рассчитывается только поддержание роста и развития."
      : "Выберите цель для расчёта калорий:",
      replyMarkup: WeightGoalKeyboard(age));
    return;
  }

  var profile = new User(
    userId, data.Height, data.Weight, data.BirthDate, data.Gender, data.ActivityLevel, data.WeightGoal);
  await userService.SaveProfileAsync(profile);
  addDataService.RemoveRecord(userId);
  stateService.RemoveState(userId);
  NutritionTargets? targets = NutritionNormCalculator.Calculate(profile);
  string confirmation = targets is null
    ? "Данные профиля сохранены. Для расчёта нормы нужны рост, вес, дата рождения, пол и активность."
    : $"Данные профиля сохранены. Ориентир КБЖУ: К {targets.Calories:0} ккал · Б {targets.ProteinGrams:0} г · Ж {targets.FatGrams:0} г · У {targets.CarbohydrateGrams:0} г в день.";
  await bot.SendMessage(chatId, confirmation, replyMarkup: mainMenu);
}

async Task SaveGenderFromTextAsync(long chatId, long userId, string text)
{
  string? gender = ParseGender(text);
  if (gender is null && text != "Не указывать")
  {
    await bot.SendMessage(chatId, "Выберите мужской, женский или «Не указывать».", replyMarkup: GenderReplyKeyboard());
    return;
  }

  var user = await userService.GetUserAsync(userId);
  await userService.SaveProfileAsync(new User(
    user.Id, user.Height, user.Weight, user.BirthDate, gender, user.ActivityLevel, user.WeightGoal));
  stateService.SetState(userId, UserState.None);
  await bot.SendMessage(chatId, "Пол обновлён.", replyMarkup: mainMenu);
}

async Task SendProfileAsync(long chatId, long userId)
{
  var user = await userService.GetUserAsync(userId);
  string text =
    $"Ваши данные:\nРост: {user.Height?.ToString(CultureInfo.CurrentCulture) ?? "не указан"} см" +
    $"\nВес: {user.Weight?.ToString("0.##", CultureInfo.CurrentCulture) ?? "не указан"} кг" +
    $"\nДата рождения: {user.BirthDate?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) ?? "не указана"}" +
    $"\nВозраст: {user.Age?.ToString(CultureInfo.InvariantCulture) ?? "не рассчитан"}" +
    $"\nПол: {GenderName(user.Gender)}" +
    $"\nАктивность: {ActivityName(user.ActivityLevel)}" +
    $"\nЦель: {WeightGoalName(user.WeightGoal)}" +
    $"\nИМТ: {user.BMI?.ToString("0.00", CultureInfo.CurrentCulture) ?? "не рассчитан"}";
  NutritionTargets? targets = NutritionNormCalculator.Calculate(user);
  text += targets is null
    ? "\nОриентир КБЖУ: заполните рост, вес, дату рождения, пол, активность и цель."
    : $"\nОриентир КБЖУ в день: К {targets.Calories:0} ккал · Б {targets.ProteinGrams:0} г · Ж {targets.FatGrams:0} г · У {targets.CarbohydrateGrams:0} г";

  await bot.SendMessage(chatId, text, replyMarkup: new InlineKeyboardMarkup(new[]
  {
    new[] { InlineKeyboardButton.WithCallbackData("Добавить / изменить данные", "profile:edit") }
  }));
}

async Task StartProfileSetupAsync(long chatId, long userId)
{
  var user = await userService.GetUserAsync(userId);
  addDataService.CreateRecord(
    userId, user.Height, user.Weight, user.BirthDate, user.Gender, user.ActivityLevel, user.WeightGoal);

  stateService.SetState(userId, UserState.WaitingForAddData);
  await ContinueProfileSetupAsync(chatId, userId);
}

async Task StartProductSearchAsync(long chatId, long userId)
{
  stateService.SetState(userId, UserState.None);
  await bot.SendMessage(chatId, "Нажмите кнопку, чтобы открыть поиск продуктов.",
    replyMarkup: new InlineKeyboardMarkup(new[]
    {
      new[] { InlineKeyboardButton.WithSwitchInlineQueryCurrentChat("Открыть поиск", "") }
    }));
}

string BuildProductSummary(Product product) =>
  $"Продукт: {product.Name}\n" +
  $"На 100 г: К {product.Calories?.ToString("0.#", CultureInfo.InvariantCulture) ?? "?"} ккал" +
  $" · Б {product.Proteins?.ToString("0.#", CultureInfo.InvariantCulture) ?? "?"} г" +
  $" · Ж {product.Fats?.ToString("0.#", CultureInfo.InvariantCulture) ?? "?"} г" +
  $" · У {product.Carbohydrates?.ToString("0.#", CultureInfo.InvariantCulture) ?? "?"} г";

InlineKeyboardMarkup BuildProductKeyboard(long productId) =>
  new(new[]
  {
    new[]
    {
      InlineKeyboardButton.WithCallbackData("Добавить в дневник", $"product:{productId}"),
      InlineKeyboardButton.WithCallbackData("Подробнее", $"product:details:{productId}")
    }
  });

string BuildProductDetailsText(Product product, IReadOnlyList<ProductNutrient> nutrients)
{
  string details = nutrients.Count == 0
    ? "Данные о микроэлементах для этого продукта пока не загружены."
    : string.Join('\n', nutrients.Select(nutrient =>
      $"{nutrient.Name}: {nutrient.AmountPer100Grams.ToString("0.####", CultureInfo.InvariantCulture)}" +
      (string.IsNullOrWhiteSpace(nutrient.Unit) ? "" : $" {nutrient.Unit}")));

  return $"{BuildProductSummary(product)}\n\nСостав на 100 г:\n{details}";
}

async Task HandleInlineQueryAsync(InlineQuery inlineQuery)
{
  IReadOnlyList<Product> products = inlineQuery.Query.Trim().Length < 2
    ? []
    : await productService.SearchAsync(inlineQuery.Query, 20);

  InlineQueryResult[] results = products.Select(product =>
  {
    string description = $"К {product.Calories?.ToString("0.#", CultureInfo.InvariantCulture) ?? "?"} ккал" +
      $" · Б {product.Proteins?.ToString("0.#", CultureInfo.InvariantCulture) ?? "?"} г" +
      $" · Ж {product.Fats?.ToString("0.#", CultureInfo.InvariantCulture) ?? "?"} г" +
      $" · У {product.Carbohydrates?.ToString("0.#", CultureInfo.InvariantCulture) ?? "?"} г на 100 г";
    return new InlineQueryResultArticle(
      product.ProductId.ToString(CultureInfo.InvariantCulture),
      product.Name,
      new InputTextMessageContent(BuildProductSummary(product)))
    {
      Description = description,
      ReplyMarkup = BuildProductKeyboard(product.ProductId)
    };
  }).ToArray();

  await bot.AnswerInlineQuery(inlineQuery.Id, results, cacheTime: 1, isPersonal: true);
}

async Task AddSelectedProductToDiaryAsync(long chatId, long userId, string mealType)
{
  long? selectedProduct = stateService.GetSelectedProduct(userId);
  decimal? amount = stateService.GetAmount(userId);
  if (stateService.GetState(userId) != UserState.WaitingForMealType ||
      selectedProduct is null || amount is null ||
      !DiaryService.MealTypes.Any(meal => meal.Key == mealType))
  {
    stateService.SetState(userId, UserState.None);
    await bot.SendMessage(chatId, "Не удалось добавить продукт. Начните добавление заново.", replyMarkup: mainMenu);
    return;
  }

  await diaryService.AddEntryAsync(userId, selectedProduct.Value, amount.Value, stateService.GetDiaryDate(userId), mealType);
  stateService.SetState(userId, UserState.None);
  stateService.SetShowMicronutrients(userId, false);
  await bot.SendMessage(chatId, "Продукт добавлен в дневник.", replyMarkup: mainMenu);
  await SendDiaryAsync(chatId, userId);
}

async Task SendDiaryAsync(long chatId, long userId, int? editMessageId = null)
{
  DateOnly date = stateService.GetDiaryDate(userId);
  DailyReport report = await diaryService.GetDailyReportAsync(userId, date);
  var user = await userService.GetUserAsync(userId);
  NutritionTargets? targets = NutritionNormCalculator.Calculate(user);
  var lines = new List<string>
  {
    $"Дневник за {date:dd.MM.yyyy}",
    $"Итого: К {FormatTotal(report.Calories, report.Products, product => product.Calories)} ккал · Б {FormatTotal(report.Proteins, report.Products, product => product.Proteins)} г · Ж {FormatTotal(report.Fats, report.Products, product => product.Fats)} г · У {FormatTotal(report.Carbohydrates, report.Products, product => product.Carbohydrates)} г"
  };
  lines.Add(targets is null
    ? "Ориентир КБЖУ не рассчитан: заполните рост, вес, дату рождения, пол, активность и цель в профиле."
    : $"Съедено / ориентир: \n" +
      $"\t · Каллории {FormatTargetProgress(report.Calories, targets.Calories)} ккал\n" +
      $"\t · Белки {FormatTargetProgress(report.Proteins, targets.ProteinGrams)} г\n" +
      $"\t · Жиры {FormatTargetProgress(report.Fats, targets.FatGrams)} г\n" +
      $"\t · Углеводы {FormatTargetProgress(report.Carbohydrates, targets.CarbohydrateGrams)} г");

  foreach (var meal in report.Meals)
  {
    lines.Add("");
    lines.Add($"{meal.DisplayName}: К {FormatTotal(meal.Calories, meal.Products, product => product.Calories)} ккал · Б {FormatTotal(meal.Proteins, meal.Products, product => product.Proteins)} г · Ж {FormatTotal(meal.Fats, meal.Products, product => product.Fats)} г · У {FormatTotal(meal.Carbohydrates, meal.Products, product => product.Carbohydrates)} г");
    if (meal.Products.Count == 0)
    {
      lines.Add("  —");
      continue;
    }

    foreach (var product in meal.Products)
      lines.Add($"  #{product.EntryId} {product.Name} — {product.AmountGrams.ToString("0.##", CultureInfo.CurrentCulture)} г");
  }

  if (report.Products.Count > 0 && report.Products.All(product =>
      product.Calories is null && product.Proteins is null && product.Fats is null && product.Carbohydrates is null))
    lines.Add("\nКБЖУ пока не загружены. Запустите синхронизацию данных нутриентов.");
  else if (report.Products.Any(product =>
      product.Calories is null || product.Proteins is null || product.Fats is null || product.Carbohydrates is null))
    lines.Add("\n* Для некоторых продуктов нутриенты отсутствуют; показаны только известные значения.");

  if (stateService.GetShowMicronutrients(userId))
  {
    var nutrients = await diaryService.GetDetailedNutritionAsync(userId, date, user.Age, user.Gender);
    if (targets is not null)
    {
      var calculatedTargets = new Dictionary<int, decimal>
      {
        [11] = targets.Calories,
        [13] = targets.ProteinGrams,
        [14] = targets.FatGrams,
        [15] = targets.CarbohydrateGrams,
        [147] = targets.MonounsaturatedFatGrams,
        [83] = targets.SaturatedFatLimitGrams,
        [178] = targets.TransFatLimitGrams
      };
      if (user.Age >= 18)
      {
        calculatedTargets[22] = targets.ThiaminMilligrams;
        calculatedTargets[84] = targets.NiacinMgNe;
      }

      foreach (var nutrient in nutrients.Where(nutrient => calculatedTargets.ContainsKey(nutrient.NutrientId)))
      {
        nutrient.DailyNorm = calculatedTargets[nutrient.NutrientId];
        nutrient.NormSource = nutrient.NutrientId is 83 or 178
          ? "ВОЗ; расчёт по EER"
          : nutrient.NutrientId is 22 or 84
            ? "EFSA; энергия × коэффициент"
          : "расчёт по профилю";
        bool isFatLimit = nutrient.NutrientId is 83 or 178;
        nutrient.NormReferenceType = isFatLimit
          ? "верхний предел"
          : nutrient.NutrientId is 11 or 22 or 84 ? "EER" : "ориентир";
        nutrient.NormUnitBasis = nutrient.NutrientId switch
        {
          178 => "WHO <1% энергии, г/день",
          22 => "0.1 mg/MJ; mg/day",
          84 => "1.6 mg NE/MJ; mg NE/day",
          _ => "КБЖУ"
        };
      }
    }

    lines.Add("");
    lines.Add("Статистика нутриентов:");
    if (nutrients.Count == 0)
      lines.Add("Для продуктов этого дня данные нутриентов отсутствуют.");
    else
      lines.AddRange(nutrients.Select(nutrient =>
        $"• {nutrient.Name}:\n\t\t\t\t\t\t" +
        $"{(nutrient.Amount.HasValue ? $"{nutrient.Amount.Value.ToString("0.##", CultureInfo.CurrentCulture)} {nutrient.Unit}".TrimEnd() : "нет данных")}" +
        (nutrient.PercentOfNorm is decimal percent && nutrient.DailyNorm is decimal dailyNorm
          ? $" ({percent.ToString("0.#", CultureInfo.CurrentCulture)}% " +
            $"{dailyNorm.ToString("0.##", CultureInfo.CurrentCulture)} {nutrient.Unit}/день)"
          : nutrient.DailyNorm is decimal norm
            ? $" (нет данных · норма {norm.ToString("0.##", CultureInfo.CurrentCulture)} {nutrient.Unit}/день)"
            : " (норма не задана)")));
  }

  var keyboard = BuildDiaryKeyboard(userId, report.Products);
  var diaryMessage = await SendLongMessageAsync(chatId, string.Join('\n', lines), keyboard, editMessageId);
  stateService.SetDiaryMessage(userId, chatId, diaryMessage.MessageId, diaryMessage.Text);
}

InlineKeyboardMarkup BuildDiaryKeyboard(long userId, IReadOnlyList<MealProduct> products)
{
  string detailAction = stateService.GetShowMicronutrients(userId) ? "diary:overview" : "diary:detail";
  string detailLabel = stateService.GetShowMicronutrients(userId) ? "КБЖУ" : "Подробнее";
  var rows = new List<InlineKeyboardButton[]>
  {
    new[]
    {
      InlineKeyboardButton.WithCallbackData("← День", "diary:previous"),
      InlineKeyboardButton.WithCallbackData("Выбрать дату", "diary:date"),
      InlineKeyboardButton.WithCallbackData("День →", "diary:next")
    },
    new[]
    {
      InlineKeyboardButton.WithSwitchInlineQueryCurrentChat("Добавить продукт", ""),
      InlineKeyboardButton.WithCallbackData(detailLabel, detailAction)
    }
  };

  if (products.Count > 0)
    rows.Add(new[] { InlineKeyboardButton.WithCallbackData("Изменить / удалить", "entry:manage") });

  return new InlineKeyboardMarkup(rows);
}

InlineKeyboardMarkup BuildMealSelectionKeyboard(DailyReport report)
{
  var rows = report.Meals
    .Where(meal => meal.Products.Count > 0)
    .Select(meal => new[]
    {
      InlineKeyboardButton.WithCallbackData(meal.DisplayName, $"entry:meal:{meal.MealType}")
    })
    .ToList();
  rows.Add(new[] { InlineKeyboardButton.WithCallbackData("Отменить", "entry:cancel") });
  return new InlineKeyboardMarkup(rows);
}

static InlineKeyboardMarkup BuildEntrySelectionKeyboard(IReadOnlyList<MealProduct> products)
{
  var rows = products
    .Take(45)
    .Select(product => new[]
    {
      InlineKeyboardButton.WithCallbackData(
        $"{product.Name} · {product.AmountGrams:0.##} г",
        $"entry:choose:{product.EntryId}")
    })
    .ToList();
  rows.Add(new[] { InlineKeyboardButton.WithCallbackData("Отменить", "entry:cancel") });
  return new InlineKeyboardMarkup(rows);
}

static InlineKeyboardMarkup BuildEntryActionsKeyboard(long entryId) => new(new[]
{
  new[]
  {
    InlineKeyboardButton.WithCallbackData("Изменить", $"entry:edit:{entryId}"),
    InlineKeyboardButton.WithCallbackData("Удалить", $"entry:delete:{entryId}")
  },
  new[] { InlineKeyboardButton.WithCallbackData("Отменить", "entry:cancel") }
});

async Task EditDiaryActionMessageAsync(
  Message message,
  string text,
  InlineKeyboardMarkup keyboard)
{
  await bot.EditMessageText(message.Chat.Id, message.MessageId, text, replyMarkup: keyboard);
}

async Task RestoreDiaryMessageAsync(long userId, Message? fallbackMessage = null)
{
  stateService.SetState(userId, UserState.None);
  var savedDiary = stateService.GetDiaryMessage(userId);
  if (savedDiary is null)
  {
    if (fallbackMessage is null)
      return;

    await SendDiaryAsync(fallbackMessage.Chat.Id, userId, fallbackMessage.MessageId);
    return;
  }

  var report = await diaryService.GetDailyReportAsync(userId, stateService.GetDiaryDate(userId));
  await bot.EditMessageText(
    savedDiary.Value.ChatId,
    savedDiary.Value.MessageId,
    savedDiary.Value.Text,
    replyMarkup: BuildDiaryKeyboard(userId, report.Products));
}

async Task<(int MessageId, string Text)> SendLongMessageAsync(
  long chatId,
  string text,
  InlineKeyboardMarkup keyboard,
  int? editMessageId = null)
{
  const int maxLength = 3800;
  var lines = text.Split('\n');
  var chunks = new List<string>();
  var current = "";
  foreach (string line in lines)
  {
    if (current.Length > 0 && current.Length + line.Length + 1 > maxLength)
    {
      chunks.Add(current);
      current = "";
    }

    current += (current.Length == 0 ? "" : "\n") + line;
  }

  if (current.Length > 0)
    chunks.Add(current);

  if (chunks.Count == 0)
    chunks.Add("Дневник пуст.");

  for (int i = 0; i < chunks.Count - 1; i++)
    await bot.SendMessage(chatId, chunks[i]);

  string finalText = chunks[^1];
  if (editMessageId is int messageId)
  {
    await bot.EditMessageText(chatId, messageId, finalText, replyMarkup: keyboard);
    return (messageId, finalText);
  }

  var sent = await bot.SendMessage(chatId, finalText, replyMarkup: keyboard);
  return (sent.MessageId, finalText);
}

static string FormatTotal(
  decimal? value,
  IReadOnlyList<MealProduct> products,
  Func<MealProduct, decimal?> selector)
{
  if (products.Count == 0)
    return "0";
  if (!value.HasValue)
    return "нет данных";
  bool incomplete = products.Any(product => selector(product) is null);
  return value.Value.ToString("0.#", CultureInfo.CurrentCulture) + (incomplete ? "*" : "");
}

static string FormatTargetProgress(decimal? consumed, decimal target)
{
  if (!consumed.HasValue)
    return $"нет данных / {target:0}";

  decimal percentage = consumed.Value / target * 100m;
  return $"{consumed.Value:0.#} / {target:0} ({percentage:0}%)";
}

static ReplyKeyboardMarkup MealReplyKeyboard() => new(new[]
{
  new[] { new KeyboardButton("Завтрак"), new KeyboardButton("Обед") },
  new[] { new KeyboardButton("Ужин"), new KeyboardButton("Перекус 1") },
  new[] { new KeyboardButton("Перекус 2") },
  new[] { new KeyboardButton("Отменить") }
})
{
  ResizeKeyboard = true,
  OneTimeKeyboard = true
};

static ReplyKeyboardMarkup GenderReplyKeyboard() => new(new[]
{
  new[] { new KeyboardButton("Мужской"), new KeyboardButton("Женский") },
  new[] { new KeyboardButton("Не указывать") },
  new[] { new KeyboardButton("Отменить") }
})
{
  ResizeKeyboard = true,
  OneTimeKeyboard = true
};

static InlineKeyboardMarkup ActivityKeyboard() => new(new[]
{
  new[] { InlineKeyboardButton.WithCallbackData("Сидячий образ жизни", "activity:sedentary") },
  new[] { InlineKeyboardButton.WithCallbackData("Низкая активность", "activity:light") },
  new[] { InlineKeyboardButton.WithCallbackData("Активный образ жизни", "activity:moderate") },
  new[] { InlineKeyboardButton.WithCallbackData("Очень высокая активность", "activity:high") }
});

static InlineKeyboardMarkup WeightGoalKeyboard(int? age) => age.HasValue && age.Value <= 18
  ? new InlineKeyboardMarkup(new[]
  {
    new[] { InlineKeyboardButton.WithCallbackData("Поддержание роста и развития", "goal:maintain") }
  })
  : new InlineKeyboardMarkup(new[]
  {
    new[] { InlineKeyboardButton.WithCallbackData("Поддержание веса", "goal:maintain") },
    new[] { InlineKeyboardButton.WithCallbackData("Снижение веса", "goal:lose") },
    new[] { InlineKeyboardButton.WithCallbackData("Набор веса", "goal:gain") }
  });

static string? ParseGender(string text) => text switch
{
  "Мужской" => "male",
  "Женский" => "female",
  "Не указывать" => null,
  _ => null
};

static string? ParseMealType(string text) => text switch
{
  "Завтрак" => "breakfast",
  "Обед" => "lunch",
  "Ужин" => "dinner",
  "Перекус 1" => "snack1",
  "Перекус 2" => "snack2",
  _ => null
};

static string GenderName(string? gender) => gender switch
{
  "male" => "мужской",
  "female" => "женский",
  _ => "не указан"
};

static string ActivityName(string? activityLevel) => activityLevel switch
{
  "sedentary" => "сидячий образ жизни",
  "light" => "низкая",
  "moderate" => "активный образ жизни",
  "high" => "очень высокая",
  _ => "не указана"
};

static string WeightGoalName(string? weightGoal) => weightGoal switch
{
  "maintain" => "поддержание",
  "lose" => "снижение веса",
  "gain" => "набор веса",
  _ => "не указана"
};

static bool TryParseDecimal(string text, out decimal value) =>
  decimal.TryParse(
    text.Trim().Replace(',', '.'),
    NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint |
      NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite,
    CultureInfo.InvariantCulture,
    out value);

static bool TryParseBirthDate(string text, out DateOnly date) =>
  DateOnly.TryParseExact(text, "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out date) &&
  date <= DateOnly.FromDateTime(DateTime.Today);

async Task OnUpdate(Update update)
{
  try
  {
    await HandleUpdateAsync(update);
  }
  catch (NpgsqlException exception)
  {
    Console.Error.WriteLine($"Database error while handling a Telegram update: {exception}");
    if (update.CallbackQuery?.Message is { } message)
      await bot.SendMessage(message.Chat.Id, "Не удалось выполнить операцию с данными. Попробуйте позже.");
    else if (update.InlineQuery is { } inlineQuery)
      await bot.AnswerInlineQuery(inlineQuery.Id, Array.Empty<InlineQueryResult>(), cacheTime: 1, isPersonal: true);
  }
}

async Task HandleUpdateAsync(Update update)
{
  if (update.InlineQuery is { } inlineQuery)
  {
    await HandleInlineQueryAsync(inlineQuery);
    return;
  }

  if (update.CallbackQuery is not { } query)
    return;

  await bot.AnswerCallbackQuery(query.Id);

  long userId = query.From.Id;
  long chatId = query.Message?.Chat.Id ?? userId;
  string data = query.Data ?? "";

  if (data.StartsWith("product:details:", StringComparison.Ordinal) &&
      long.TryParse(data["product:details:".Length..], out long detailsProductId))
  {
    var product = await productService.GetByIdAsync(detailsProductId);
    if (product is null)
      return;

    IReadOnlyList<ProductNutrient> nutrients = await productService.GetNutrientsAsync(detailsProductId);
    string detailsText = BuildProductDetailsText(product, nutrients);
    var detailsKeyboard = new InlineKeyboardMarkup(new[]
    {
      new[]
      {
        InlineKeyboardButton.WithCallbackData("Добавить в дневник", $"product:{product.ProductId}"),
        InlineKeyboardButton.WithCallbackData("Назад", $"product:back:{product.ProductId}")
      }
    });

    if (query.Message is { } detailsMessage)
      await bot.EditMessageText(detailsMessage.Chat.Id, detailsMessage.MessageId, detailsText,
        replyMarkup: detailsKeyboard);
    else if (!string.IsNullOrEmpty(query.InlineMessageId))
      await bot.EditMessageText(query.InlineMessageId, detailsText, replyMarkup: detailsKeyboard);

    return;
  }

  if (data.StartsWith("product:back:", StringComparison.Ordinal) &&
      long.TryParse(data["product:back:".Length..], out long backProductId))
  {
    var product = await productService.GetByIdAsync(backProductId);
    if (product is null)
      return;

    string summary = BuildProductSummary(product);
    var summaryKeyboard = BuildProductKeyboard(product.ProductId);
    if (query.Message is { } summaryMessage)
      await bot.EditMessageText(summaryMessage.Chat.Id, summaryMessage.MessageId, summary,
        replyMarkup: summaryKeyboard);
    else if (!string.IsNullOrEmpty(query.InlineMessageId))
      await bot.EditMessageText(query.InlineMessageId, summary, replyMarkup: summaryKeyboard);

    return;
  }

  if (data.StartsWith("product:", StringComparison.Ordinal) &&
      long.TryParse(data["product:".Length..], out long productId))
  {
    var product = await productService.GetByIdAsync(productId);
    if (product is null)
    {
      await bot.SendMessage(chatId, "Продукт больше не найден. Повторите inline-поиск.",
        replyMarkup: mainMenu);
      return;
    }

    stateService.SetSelectedProduct(userId, productId);
    stateService.SetState(userId, UserState.WaitingForProductAmount);
    await bot.SendMessage(userId,
      $"Вы выбрали «{product.Name}». Введите количество в граммах.",
      replyMarkup: cancelKeyboard);
    return;
  }

  if (query.Message is null)
    return;

  if (data == "entry:manage")
  {
    stateService.SetState(userId, UserState.None);
    stateService.SetDiaryMessage(userId, chatId, query.Message.MessageId, query.Message.Text ?? "Дневник");
    var report = await diaryService.GetDailyReportAsync(userId, stateService.GetDiaryDate(userId));
    await EditDiaryActionMessageAsync(
      query.Message,
      "Выберите приём пищи:",
      BuildMealSelectionKeyboard(report));
    return;
  }

  if (data == "entry:cancel")
  {
    await RestoreDiaryMessageAsync(userId, query.Message);
    return;
  }

  if (data.StartsWith("entry:meal:", StringComparison.Ordinal))
  {
    string mealType = data["entry:meal:".Length..];
    var report = await diaryService.GetDailyReportAsync(userId, stateService.GetDiaryDate(userId));
    var meal = report.Meals.FirstOrDefault(candidate => candidate.MealType == mealType);
    if (meal is null)
      return;

    await EditDiaryActionMessageAsync(
      query.Message,
      $"Выберите продукт — {meal.DisplayName}:",
      BuildEntrySelectionKeyboard(meal.Products));
    return;
  }

  if (data.StartsWith("entry:choose:", StringComparison.Ordinal) &&
      long.TryParse(data["entry:choose:".Length..], out long chosenEntryId))
  {
    var report = await diaryService.GetDailyReportAsync(userId, stateService.GetDiaryDate(userId));
    var selectedEntry = report.Products.FirstOrDefault(product => product.EntryId == chosenEntryId);
    if (selectedEntry is null)
      return;

    stateService.SetSelectedEntry(userId, chosenEntryId);
    await EditDiaryActionMessageAsync(
      query.Message,
      $"Выбрано: {selectedEntry.Name} · {selectedEntry.AmountGrams:0.##} г",
      BuildEntryActionsKeyboard(chosenEntryId));
    return;
  }

  if (data.StartsWith("entry:edit:", StringComparison.Ordinal) &&
      long.TryParse(data["entry:edit:".Length..], out long editEntryId))
  {
    stateService.SetSelectedEntry(userId, editEntryId);
    stateService.SetDiaryMessage(userId, chatId, query.Message.MessageId,
      stateService.GetDiaryMessage(userId)?.Text ?? query.Message.Text ?? "Дневник");
    stateService.SetState(userId, UserState.WaitingForDiaryEntryAmount);
    await EditDiaryActionMessageAsync(
      query.Message,
      "Введите новое количество в граммах:",
      new InlineKeyboardMarkup(new[]
      {
        new[] { InlineKeyboardButton.WithCallbackData("Отменить", "entry:cancel") }
      }));
    return;
  }

  if (data.StartsWith("entry:delete:", StringComparison.Ordinal) &&
      long.TryParse(data["entry:delete:".Length..], out long deleteEntryId))
  {
    bool deleted = await diaryService.DeleteEntryAsync(userId, deleteEntryId);
    stateService.SetState(userId, UserState.None);
    if (deleted)
      await SendDiaryAsync(chatId, userId, query.Message.MessageId);
    else
      await EditDiaryActionMessageAsync(
        query.Message,
        "Запись не найдена или уже удалена.",
        new InlineKeyboardMarkup(new[]
        {
          new[] { InlineKeyboardButton.WithCallbackData("Отменить", "entry:cancel") }
        }));
    return;
  }

  if (data == "profile:edit")
  {
    stateService.SetState(userId, UserState.None);
    await SendProfileEditMenuAsync(chatId);
    return;
  }

  if (data.StartsWith("activity:", StringComparison.Ordinal))
  {
    string activityLevel = data["activity:".Length..];
    if (activityLevel is not ("sedentary" or "light" or "moderate" or "high"))
      return;

    if (stateService.GetState(userId) == UserState.WaitingForAddData)
    {
      addDataService.AddActivityLevel(userId, activityLevel);
      await ContinueProfileSetupAsync(chatId, userId);
      return;
    }

    var user = await userService.GetUserAsync(userId);
    await userService.SaveProfileAsync(new User(
      user.Id, user.Height, user.Weight, user.BirthDate, user.Gender, activityLevel, user.WeightGoal));
    await bot.SendMessage(chatId, "Уровень активности обновлён.", replyMarkup: mainMenu);
    await SendProfileAsync(chatId, userId);
    return;
  }

  if (data.StartsWith("goal:", StringComparison.Ordinal))
  {
    string weightGoal = data["goal:".Length..];
    if (weightGoal is not ("maintain" or "lose" or "gain"))
      return;

    if (stateService.GetState(userId) == UserState.WaitingForAddData)
    {
      var profileData = addDataService.GetDataUser(userId);
      int? age = new User(
        userId, profileData.Height, profileData.Weight, profileData.BirthDate, profileData.Gender).Age;
      if (age <= 18 && weightGoal != "maintain")
      {
        await bot.SendMessage(chatId, "Для пользователей до 19 лет доступен только ориентир поддержания роста и развития.");
        return;
      }

      addDataService.AddWeightGoal(userId, weightGoal);
      await ContinueProfileSetupAsync(chatId, userId);
      return;
    }

    var user = await userService.GetUserAsync(userId);
    if (user.Age <= 18 && weightGoal != "maintain")
    {
      await bot.SendMessage(chatId, "Для пользователей до 19 лет доступен только ориентир поддержания роста и развития.");
      return;
    }

    await userService.SaveProfileAsync(new User(
      user.Id, user.Height, user.Weight, user.BirthDate, user.Gender, user.ActivityLevel, weightGoal));
    await bot.SendMessage(chatId, "Цель обновлена.", replyMarkup: mainMenu);
    await SendProfileAsync(chatId, userId);
    return;
  }

  if (data.StartsWith("gender:", StringComparison.Ordinal))
  {
    string? gender = data switch
    {
      "gender:male" => "male",
      "gender:female" => "female",
      "gender:unspecified" => null,
      _ => null
    };

    if (stateService.GetState(userId) == UserState.WaitingForAddData)
    {
      addDataService.AddGender(userId, gender);
      await ContinueProfileSetupAsync(chatId, userId);
      return;
    }

    var user = await userService.GetUserAsync(userId);
    await userService.SaveProfileAsync(new User(
      user.Id, user.Height, user.Weight, user.BirthDate, gender, user.ActivityLevel, user.WeightGoal));
    stateService.SetState(userId, UserState.None);
    await bot.SendMessage(chatId, "Пол обновлён.", replyMarkup: mainMenu);
    return;
  }

  if (data.StartsWith("profile:", StringComparison.Ordinal))
  {
    string field = data["profile:".Length..];
    UserState newState = field switch
    {
      "height" => UserState.WaitingForHeight,
      "weight" => UserState.WaitingForWeight,
      "birthdate" => UserState.WaitingForBirthDate,
      _ => UserState.None
    };

    if (field == "gender")
    {
      stateService.SetState(userId, UserState.WaitingForGender);
      await bot.SendMessage(chatId, "Выберите пол или «Не указывать».", replyMarkup: GenderReplyKeyboard());
      return;
    }

    if (field == "activity")
    {
      await bot.SendMessage(chatId, "Выберите уровень физической активности:", replyMarkup: ActivityKeyboard());
      return;
    }

    if (field == "goal")
    {
      var user = await userService.GetUserAsync(userId);
      await bot.SendMessage(chatId, "Выберите цель для расчёта нормы:",
        replyMarkup: WeightGoalKeyboard(user.Age));
      return;
    }

    if (field == "complete")
    {
      await StartProfileSetupAsync(chatId, userId);
      return;
    }

    stateService.SetState(userId, newState);
    string prompt = field switch
    {
      "height" => "Введите рост в сантиметрах (50–300).",
      "weight" => "Введите вес в килограммах (больше 0 и не более 500).",
      "birthdate" => "Введите дату рождения в формате дд.ММ.гггг.",
      _ => "Неизвестное поле."
    };
    await bot.SendMessage(chatId, prompt, replyMarkup: cancelKeyboard);
    return;
  }

  if (data.StartsWith("meal:", StringComparison.Ordinal))
  {
    string mealType = data["meal:".Length..];
    await AddSelectedProductToDiaryAsync(chatId, userId, mealType);
    return;
  }

  switch (data)
  {
    case "Добавить":
      await StartProfileSetupAsync(chatId, userId);
      break;
    case "Изменить Данные":
      await SendProfileEditMenuAsync(chatId);
      break;
    case "Изменить рост":
      stateService.SetState(userId, UserState.WaitingForHeight);
      await bot.SendMessage(chatId, "Введите рост в сантиметрах (50–300).");
      break;
    case "Изменить вес":
      stateService.SetState(userId, UserState.WaitingForWeight);
      await bot.SendMessage(chatId, "Введите вес в килограммах (больше 0 и не более 500).");
      break;
    case "Изменить дату рождения":
      stateService.SetState(userId, UserState.WaitingForBirthDate);
      await bot.SendMessage(chatId, "Введите дату рождения в формате дд.ММ.гггг.");
      break;
    case "diary:add":
      await StartProductSearchAsync(chatId, userId);
      break;
    case "diary:previous":
      stateService.SetDiaryDate(userId, stateService.GetDiaryDate(userId).AddDays(-1));
      await SendDiaryAsync(chatId, userId, query.Message.MessageId);
      break;
    case "diary:next":
      stateService.SetDiaryDate(userId, stateService.GetDiaryDate(userId).AddDays(1));
      await SendDiaryAsync(chatId, userId, query.Message.MessageId);
      break;
    case "diary:date":
      stateService.SetState(userId, UserState.WaitingForDiaryDate);
      await bot.SendMessage(chatId, "Введите дату дневника в формате дд.ММ.гггг или нажмите «Отменить».",
        replyMarkup: cancelKeyboard);
      break;
    case "diary:detail":
      stateService.SetShowMicronutrients(userId, true);
      await SendDiaryAsync(chatId, userId, query.Message.MessageId);
      break;
    case "diary:overview":
      stateService.SetShowMicronutrients(userId, false);
      await SendDiaryAsync(chatId, userId, query.Message.MessageId);
      break;
    case "diary:refresh":
      await SendDiaryAsync(chatId, userId, query.Message.MessageId);
      break;
    default:
      break;
  }
}

async Task SendProfileEditMenuAsync(long chatId)
{
  await bot.SendMessage(chatId, "Выберите поле профиля:",
    replyMarkup: new InlineKeyboardMarkup(new[]
    {
      new[] { InlineKeyboardButton.WithCallbackData("Рост", "profile:height"), InlineKeyboardButton.WithCallbackData("Вес", "profile:weight") },
      new[] { InlineKeyboardButton.WithCallbackData("Дата рождения", "profile:birthdate"), InlineKeyboardButton.WithCallbackData("Пол", "profile:gender") },
      new[] { InlineKeyboardButton.WithCallbackData("Активность", "profile:activity"), InlineKeyboardButton.WithCallbackData("Цель", "profile:goal") },
      new[] { InlineKeyboardButton.WithCallbackData("Заполнить пропущенные", "profile:complete") }
    }));
}
