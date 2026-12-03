# Food diary Telegram bot

The application uses .NET 10, Telegram.Bot, and PostgreSQL. Database schema changes are applied idempotently at application startup and before import commands.

## Configuration

Set these environment variables; do not put credentials in source files:

- `DATABASE_CONNECTION_STRING` — an Npgsql connection string.
- `TELEGRAM_BOT_TOKEN` — required only when running the bot.

The bot token previously present in source code should be revoked and replaced before use.

## Import reference data

Run commands from the project directory. The default data directory is `./Data`; an alternate directory can be passed as the second argument:

```sh
dotnet run -- --import-reference-data
dotnet run -- --import-reference-data /path/to/Data
```

This imports `foods_full.json`, `NewNutrients.csv`, and `NutrientDailyNorms.csv`. The nutrient CSV is authoritative: IDs absent from it and their product values and daily norms are removed in the same transaction. The product ID from the source JSON is retained as `products.external_id`.

## Synchronize product nutrients

```sh
dotnet run -- --sync-food-nutrients
dotnet run -- --sync-food-nutrients --retry-all
```

The first command processes products that are not fully synchronized; the second retries every product without reimporting the product catalog or changing diary entries. Before syncing, the importer reads the currently loaded nutrient IDs and only parses and saves those IDs from each API response; the API itself returns the full nutrient object. Run `--import-nutrient-reference` first if the allowed list has changed, then use `dotnet run -- --sync-food-nutrients --retry-all` to refresh values for every product. Requests are batched, with at least five seconds between API requests and at least half a second between processing products within a batch. The API returns each batch in one response, so the half-second interval paces local processing; it cannot delay elements as they arrive over the network. Rate-limit responses honor the server's `Retry-After` header when present; otherwise the importer waits one minute and makes only a few retries before stopping. A rate-limited batch is left pending, not marked as failed. Network/DNS failures also stop the import without marking the current batch or remaining products as failed. Product-specific API/data errors and unknown nutrient IDs are logged, and product-specific failure status is stored in PostgreSQL.

The importer calls `https://health-diet.ru/api3/Food/GetFoods` with a `foodSources` array containing `{ "id_s": 0, "id": <source product id> }`. Nutrient values are stored by the nutrient IDs returned in `result.foods[].nutrients`; names and units come from `NewNutrients.csv`. If the API omits one of the primary KБЖУ values (nutrient IDs 11, 13, 14, or 15), the importer stores it as zero and marks the product synchronized. API keys beginning with `_` and numeric nutrient IDs absent from the imported nutrient reference are ignored. On startup, previously stored "Неизвестный нутриент ..." placeholders and their product values are deleted.

## Check database contents

```sh
dotnet run -- --check-data
```

This prints table counts, nutrient synchronization states, missing primary KБЖУ data, invalid/orphan references, placeholder nutrient names, and the most recent recorded sync errors. It only reads application data; startup still runs the idempotent schema initialization.

## Run the bot

```sh
dotnet run
```

In the diary, the «Добавить продукт» inline button opens product search directly. Entry management stays in the diary message: choose a meal, choose a product, then edit or delete it; «Отменить» restores the diary controls.

Enable inline mode for the bot via @BotFather before using product search. In the diary, press «Добавить продукт» to open inline search directly; type a Russian product name and choose a result.

The bot supports product search, adding diary entries to one of five meals, changing or deleting an entry, date navigation, daily KБЖУ, and a detailed nutrient view. Nutrient data is read from PostgreSQL; displaying a diary does not call the external API. Prompts that wait for user input show an «Отменить» keyboard button.

The profile collects gender, activity level, and weight goal in addition to height, weight, and birth date. Daily energy is estimated using the DRI Estimated Energy Requirement equations for ages 3 and older, with separate physical-activity coefficients by sex and age group. Adults can select maintenance, weight loss, or weight gain; weight goals for users under 19 are limited to maintenance. Protein, fat, and carbohydrate targets are estimated as 15%, 30%, and 55% of energy, respectively. The diary shows consumed amounts against these targets and the profile shows the calculated targets.

These are approximate informational targets, not medical advice. They are not intended for pregnancy or breastfeeding; personalized targets are unavailable for users under 3, or when height, weight, birth date, sex, activity, or goal is missing. Adult weight-loss/gain goals adjust estimated energy by 300 kcal/day.

The nutrient reference catalog is limited to the IDs in `Data/NewNutrients.csv`; importing it removes other nutrient definitions and their product values. Age-/sex-based reference values are loaded from `Data/NutrientDailyNorms.csv`, which requires the columns `nutrient_id,gender,age_min,age_max,amount,reference_type,unit_basis`; an optional `source` column is also accepted. Profile-calculated targets for calories, protein, fat, carbohydrates, and monounsaturated fat override catalog values in reports. The monounsaturated-fat target is estimated as 10% of profile EER, converted to grams at 9 kcal/g. The detailed diary shows intake, percent, daily reference amount, and unit in a compact format. Missing intake is shown as missing rather than zero. Saturated and monounsaturated fats (83/147) remain visible even if the food data has no value for them. Nutrients with age-based norms, including vitamin B12, vitamin D, and fiber, are shown even when the day's food data has no amount for them.

Some listed values are estimates or proxies rather than exact recommendations for the corresponding aggregate field: folates (ID 26, DFE conversion basis is not confirmed by the food API), beta-carotene (74), total PUFA (148), and total omega-3/omega-6 (212/213). Water (12) reference values include drinks, while the diary currently records water from foods only. Profile-based targets also include saturated/trans-fat upper limits (83/178), not goals. The cobalt (44) reference values use the international values supplied in the project request for ages 1 and older; they are informational, and pregnancy/lactation adjustments are not modeled. No generally accepted daily intake target is established for silicon (34), vanadium (42), or cholesterol (55).

Reload/update the norm data together with the reference data:

```sh
dotnet run -- --import-reference-data
```

Update the nutrient allowlist and its norms without reimporting the product catalog:

```sh
dotnet run -- --import-nutrient-reference
```

`--import-nutrient-reference` updates the allowed nutrient definitions, removes values for IDs no longer present, and reloads the full norm dataset. `--import-nutrient-norms` loads only the age-/sex-based norms from the CSV.
