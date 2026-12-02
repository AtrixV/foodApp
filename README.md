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

This imports `foods_full.json` and `NewNutrients.csv` using upserts, so rerunning the command does not create duplicates. The product ID from the source JSON is retained as `products.external_id`.

## Synchronize product nutrients

```sh
dotnet run -- --sync-food-nutrients
dotnet run -- --sync-food-nutrients --retry-all
```

The first command processes products that are not fully synchronized; the second retries every product. Requests are batched, with at least five seconds between API requests and at least half a second between processing products within a batch. The API returns each batch in one response, so the half-second interval paces local processing; it cannot delay elements as they arrive over the network. Rate-limit responses honor the server's `Retry-After` header when present; otherwise the importer waits one minute and makes only a few retries before stopping. A rate-limited batch is left pending, not marked as failed. Network/DNS failures also stop the import without marking the current batch or remaining products as failed. Product-specific API/data errors and unknown nutrient IDs are logged, and product-specific failure status is stored in PostgreSQL.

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

Enable inline mode for the bot via @BotFather before using product search. Search from a bot chat using «Поиск» or «Добавить продукт», press the inline-search button, and type a Russian product name. Choose a result; the bot will ask for grams and the meal in its private chat.

The bot supports product search, adding diary entries to one of five meals, changing or deleting an entry, date navigation, daily KБЖУ, and a detailed nutrient view. Nutrient data is read from PostgreSQL; displaying a diary does not call the external API. Prompts that wait for user input show an «Отменить» keyboard button.

Profile gender is optional. `nutrient_daily_norms` is created but intentionally not prefilled: the repository contains no documented source for daily allowances. Detailed reports show nutrient amounts and display a percentage only when a matching norm has been added to that table.

To load a norm after selecting a documented source, insert it into `nutrient_daily_norms` with `nutrient_id`, `amount`, and the applicable `gender`, `age_min`, and `age_max` (use `NULL` for an unrestricted category). Gender values are `male` and `female`. The corresponding `nutrient_id` is the ID from `NewNutrients.csv`; the amount must use the unit shown there.
