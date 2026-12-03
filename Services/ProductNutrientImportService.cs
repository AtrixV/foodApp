using System.Net;
using System.Net.Http.Json;
using System.Globalization;
using System.Text.Json;
using Npgsql;

public sealed class ProductNutrientImportService
{
  private sealed class RateLimitException : Exception
  {
    public TimeSpan RetryAfter { get; }

    public RateLimitException(string message, TimeSpan? retryAfter = null)
      : base(message)
    {
      RetryAfter = retryAfter ?? TimeSpan.FromSeconds(60);
    }
  }

  private const string ApiUrl = "https://health-diet.ru/api3/Food/GetFoods";
  private const int BatchSize = 25;
  private const int MaximumRateLimitRetries = 3;
  private static readonly TimeSpan MinimumRequestInterval = TimeSpan.FromSeconds(5);
  private static readonly TimeSpan MinimumProductProcessingInterval = TimeSpan.FromMilliseconds(500);
  private readonly NpgsqlDataSource _dataSource;
  private readonly HttpClient _httpClient;
  private DateTimeOffset _nextRequestAt = DateTimeOffset.MinValue;

  public ProductNutrientImportService(NpgsqlDataSource dataSource, HttpClient httpClient)
  {
    _dataSource = dataSource;
    _httpClient = httpClient;
    _httpClient.Timeout = TimeSpan.FromSeconds(30);
  }

  public async Task SyncAsync(bool retryAll = false)
  {
    HashSet<int> allowedNutrientIds = await GetAllowedNutrientIdsAsync();
    if (allowedNutrientIds.Count == 0)
      throw new InvalidOperationException("No nutrient definitions are loaded; import the nutrient reference before syncing.");

    Console.WriteLine($"Nutrient IDs to retain: {string.Join(", ", allowedNutrientIds.Order())}.");
    var productIds = await GetProductIdsAsync(retryAll);
    Console.WriteLine($"Products to synchronize: {productIds.Count}.");

    for (int offset = 0; offset < productIds.Count; offset += BatchSize)
    {
      long[] batch = productIds.Skip(offset).Take(BatchSize).ToArray();
      try
      {
        var responses = await FetchWithRateLimitRetryAsync(batch, allowedNutrientIds);
        for (int index = 0; index < batch.Length; index++)
        {
          long productId = batch[index];
          try
          {
            if (responses.TryGetValue(productId, out var nutrients))
              await SaveOrLogFailureAsync(productId, nutrients);
            else
              await MarkFailureAsync(productId, "API response did not contain this product.");
          }
          finally
          {
            if (index < batch.Length - 1)
              await Task.Delay(MinimumProductProcessingInterval);
          }
        }
      }
      catch (Exception exception) when (exception is JsonException or InvalidDataException)
      {
        Console.Error.WriteLine($"Batch {offset + 1}-{offset + batch.Length} failed: {exception.Message}. Retrying individually.");
        for (int index = 0; index < batch.Length; index++)
        {
          long productId = batch[index];
          try
          {
            try
            {
              var response = await FetchWithRateLimitRetryAsync([productId], allowedNutrientIds);
              if (response.TryGetValue(productId, out var nutrients))
                await SaveOrLogFailureAsync(productId, nutrients);
              else
                await MarkFailureAsync(productId, "API response did not contain this product.");
            }
            catch (Exception itemException) when (
              itemException is HttpRequestException or TaskCanceledException)
            {
              Console.Error.WriteLine(
                $"Network request failed at product {productId}: {itemException.Message}. " +
                "Import stopped; this product and remaining products were left pending.");
              return;
            }
            catch (Exception itemException) when (itemException is JsonException or InvalidDataException)
            {
              Console.Error.WriteLine($"Product {productId} returned invalid API data: {itemException.Message}");
              await MarkFailureAsync(productId, itemException.Message);
            }
            catch (RateLimitException itemException)
            {
              Console.Error.WriteLine(
                $"API rate limit reached at product {productId}: {itemException.Message}. " +
                "Import stopped; remaining products were left pending. Wait before rerunning.");
              return;
            }
          }
          finally
          {
            if (index < batch.Length - 1)
              await Task.Delay(MinimumProductProcessingInterval);
          }
        }
      }
      catch (RateLimitException exception)
      {
        Console.Error.WriteLine(
          $"API rate limit reached at product {batch[0]}: {exception.Message}. " +
          "Import stopped; this batch and remaining products were left pending. Wait before rerunning.");
        return;
      }
      catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
      {
        Console.Error.WriteLine(
          $"Network request failed for batch {offset + 1}-{offset + batch.Length}: {exception.Message}. " +
          "Import stopped; this batch and remaining products were left pending.");
        return;
      }

    }
  }

  private async Task<Dictionary<long, Dictionary<int, decimal>>> FetchWithRateLimitRetryAsync(
    long[] productIds,
    IReadOnlySet<int> allowedNutrientIds)
  {
    for (int attempt = 0; ; attempt++)
    {
      try
      {
        return await FetchAsync(productIds, allowedNutrientIds);
      }
      catch (RateLimitException exception) when (attempt < MaximumRateLimitRetries)
      {
        TimeSpan delay = exception.RetryAfter < TimeSpan.FromSeconds(5)
          ? TimeSpan.FromSeconds(5)
          : exception.RetryAfter;
        Console.Error.WriteLine(
          $"API rate limit reached. Waiting {delay.TotalSeconds:0} seconds before retry " +
          $"{attempt + 1}/{MaximumRateLimitRetries}. Response: {exception.Message}");
        await Task.Delay(delay);
      }
    }
  }

  private async Task<HashSet<int>> GetAllowedNutrientIdsAsync()
  {
    await using var command = _dataSource.CreateCommand("SELECT id FROM nutrients ORDER BY id");
    var ids = new HashSet<int>();
    await using var reader = await command.ExecuteReaderAsync();
    while (await reader.ReadAsync())
      ids.Add(reader.GetInt32(0));
    return ids;
  }

  private async Task<List<long>> GetProductIdsAsync(bool retryAll)
  {
    await using var command = _dataSource.CreateCommand(
      retryAll
        ? "SELECT external_id FROM products ORDER BY external_id"
        : """
          SELECT p.external_id
          FROM products p
          LEFT JOIN product_nutrient_sync_status s ON s.product_id = p.external_id
          WHERE s.status IS DISTINCT FROM 'success'
          ORDER BY p.external_id
          """);
    var ids = new List<long>();
    await using var reader = await command.ExecuteReaderAsync();
    while (await reader.ReadAsync())
      ids.Add(reader.GetInt64(0));
    return ids;
  }

  private async Task<Dictionary<long, Dictionary<int, decimal>>> FetchAsync(
    long[] productIds,
    IReadOnlySet<int> allowedNutrientIds)
  {
    using var response = await SendWithRetryAsync(productIds);
    string json = await response.Content.ReadAsStringAsync();
    using var document = JsonDocument.Parse(json);
    var root = document.RootElement;

    if (root.ValueKind != JsonValueKind.Object ||
        !root.TryGetProperty("success", out var success) ||
        success.ValueKind != JsonValueKind.Number ||
        !success.TryGetInt32(out int successValue) ||
        successValue != 1)
    {
      string error = root.ValueKind == JsonValueKind.Object &&
        root.TryGetProperty("error", out var errorElement)
        ? errorElement.ToString()
        : "API returned an invalid response.";
      if (root.ValueKind == JsonValueKind.Object &&
          root.TryGetProperty("errorType", out var errorType) &&
          errorType.ValueKind == JsonValueKind.String &&
          errorType.GetString() == "RateLimit")
        throw new RateLimitException(error);
      throw new InvalidDataException(error);
    }

    if (!root.TryGetProperty("result", out var result) ||
        result.ValueKind != JsonValueKind.Object ||
        !result.TryGetProperty("foods", out var foods) ||
        foods.ValueKind != JsonValueKind.Array)
      throw new InvalidDataException("API response is missing result.foods.");

    var knownIds = productIds.ToHashSet();
    var parsed = new Dictionary<long, Dictionary<int, decimal>>();
    foreach (var food in foods.EnumerateArray())
    {
      if (food.ValueKind != JsonValueKind.Object ||
          !food.TryGetProperty("foodSource", out var source) ||
          source.ValueKind != JsonValueKind.Object ||
          !source.TryGetProperty("id_s", out var sourceId) ||
          sourceId.ValueKind != JsonValueKind.Number ||
          !sourceId.TryGetInt32(out int sourceValue) ||
          sourceValue != 0 ||
          !source.TryGetProperty("id", out var idElement) ||
          !idElement.TryGetInt64(out long productId) ||
          !knownIds.Contains(productId) ||
          !food.TryGetProperty("nutrients", out var nutrientsElement) ||
          nutrientsElement.ValueKind != JsonValueKind.Object)
        continue;

      var nutrients = new Dictionary<int, decimal>();
      foreach (var nutrient in nutrientsElement.EnumerateObject())
      {
        if (nutrient.Name.StartsWith('_'))
          continue;

        if (!int.TryParse(nutrient.Name, out int nutrientId) || nutrientId <= 0)
        {
          Console.Error.WriteLine($"Product {productId} returned an invalid nutrient id '{nutrient.Name}'.");
          continue;
        }

        if (!allowedNutrientIds.Contains(nutrientId))
          continue;

        decimal amount = 0;
        bool hasAmount = nutrient.Value.ValueKind == JsonValueKind.Number &&
          nutrient.Value.TryGetDecimal(out amount);
        if (!hasAmount && nutrient.Value.ValueKind == JsonValueKind.String)
          hasAmount = decimal.TryParse(
            nutrient.Value.GetString(),
            NumberStyles.Number,
            CultureInfo.InvariantCulture,
            out amount);
        if (hasAmount)
          nutrients[nutrientId] = amount;
        else
          Console.Error.WriteLine($"Product {productId} returned a non-numeric value for nutrient {nutrientId}.");
      }

      parsed[productId] = nutrients;
    }

    return parsed;
  }

  private async Task<HttpResponseMessage> SendWithRetryAsync(long[] productIds)
  {
    Exception? lastError = null;
    for (int attempt = 0; attempt < 3; attempt++)
    {
      TimeSpan wait = _nextRequestAt - DateTimeOffset.UtcNow;
      if (wait > TimeSpan.Zero)
        await Task.Delay(wait);

      _nextRequestAt = DateTimeOffset.UtcNow + MinimumRequestInterval;
      try
      {
        using var request = new HttpRequestMessage(HttpMethod.Post, ApiUrl)
        {
          Content = JsonContent.Create(new
          {
            foodSources = productIds.Select(id => new { id_s = 0, id }).ToArray()
          })
        };
        request.Headers.Accept.ParseAdd("application/json");
        var response = await _httpClient.SendAsync(request);
        if (response.IsSuccessStatusCode)
          return response;

        string body = await response.Content.ReadAsStringAsync();
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
          TimeSpan? retryAfter = response.Headers.RetryAfter?.Delta;
          if (retryAfter is null && response.Headers.RetryAfter?.Date is { } retryDate)
            retryAfter = retryDate - DateTimeOffset.UtcNow;

          string error = body;
          try
          {
            using var errorDocument = JsonDocument.Parse(body);
            if (errorDocument.RootElement.TryGetProperty("error", out var errorElement))
              error = errorElement.ToString();
          }
          catch (JsonException)
          {
            // Preserve a non-JSON response body for diagnostics.
          }

          response.Dispose();
          throw new RateLimitException(error, retryAfter);
        }

        if ((int)response.StatusCode < 500)
        {
          response.Dispose();
          throw new InvalidDataException($"API returned {(int)response.StatusCode}: {body}");
        }

        response.Dispose();
        lastError = new HttpRequestException($"API returned {(int)response.StatusCode}.");
      }
      catch (HttpRequestException exception)
      {
        lastError = exception;
      }

      if (attempt < 2)
        await Task.Delay(TimeSpan.FromSeconds(attempt + 1));
    }

    throw new HttpRequestException(
      $"Food API request failed after retries: {lastError?.Message ?? "unknown network error"}",
      lastError);
  }

  private async Task SaveNutrientsAsync(long productId, Dictionary<int, decimal> nutrients)
  {
    nutrients.TryAdd(11, 0);
    nutrients.TryAdd(13, 0);
    nutrients.TryAdd(14, 0);
    nutrients.TryAdd(15, 0);

    await using var transaction = await _dataSource.OpenConnectionAsync();
    await using var dbTransaction = await transaction.BeginTransactionAsync();

    await using (var deleteOldValues = new NpgsqlCommand(
      "DELETE FROM product_nutrients WHERE product_id = $1", transaction, dbTransaction))
    {
      deleteOldValues.Parameters.AddWithValue(productId);
      await deleteOldValues.ExecuteNonQueryAsync();
    }

    if (nutrients.Count > 0)
    {
      int[] nutrientIds = nutrients.Keys.ToArray();
      decimal[] amounts = nutrientIds.Select(id => nutrients[id]).ToArray();

      await using var save = new NpgsqlCommand(
        """
        INSERT INTO product_nutrients (product_id, nutrient_id, amount_per_100g)
        SELECT $1, nutrient_id, amount
        FROM UNNEST($2::INTEGER[], $3::NUMERIC[]) AS values_to_save(nutrient_id, amount)
        JOIN nutrients n ON n.id = values_to_save.nutrient_id
        ON CONFLICT (product_id, nutrient_id)
        DO UPDATE SET amount_per_100g = EXCLUDED.amount_per_100g
        """, transaction, dbTransaction);
      save.Parameters.AddWithValue(productId);
      save.Parameters.AddWithValue(nutrientIds);
      save.Parameters.AddWithValue(amounts);
      await save.ExecuteNonQueryAsync();
    }

    await using (var status = new NpgsqlCommand(
      """
      INSERT INTO product_nutrient_sync_status (product_id, status, error, attempted_at, fetched_at)
      VALUES ($1, $2, NULL, NOW(), CASE WHEN $2 = 'success' THEN NOW() ELSE NULL END)
      ON CONFLICT (product_id) DO UPDATE SET
        status = EXCLUDED.status,
        error = NULL,
        attempted_at = NOW(),
        fetched_at = CASE WHEN EXCLUDED.status = 'success' THEN NOW() ELSE product_nutrient_sync_status.fetched_at END
      """, transaction, dbTransaction))
    {
      status.Parameters.AddWithValue(productId);
      status.Parameters.AddWithValue("success");
      await status.ExecuteNonQueryAsync();
    }

    await dbTransaction.CommitAsync();
  }

  private async Task SaveOrLogFailureAsync(long productId, Dictionary<int, decimal> nutrients)
  {
    try
    {
      await SaveNutrientsAsync(productId, nutrients);
    }
    catch (NpgsqlException exception)
    {
      Console.Error.WriteLine($"Could not save nutrient data for product {productId}: {exception.Message}");
      await MarkFailureAsync(productId, exception.Message);
    }
  }

  private async Task MarkFailureAsync(long productId, string error)
  {
    Console.Error.WriteLine($"Nutrient sync failed for product {productId}: {error}");
    await using var command = _dataSource.CreateCommand(
      """
      INSERT INTO product_nutrient_sync_status (product_id, status, error, attempted_at)
      VALUES ($1, 'failed', $2, NOW())
      ON CONFLICT (product_id) DO UPDATE SET
        status = 'failed',
        error = EXCLUDED.error,
        attempted_at = NOW()
      """);
    command.Parameters.AddWithValue(productId);
    command.Parameters.AddWithValue(error);
    await command.ExecuteNonQueryAsync();
  }
}
