using Npgsql;

public sealed class DatabaseService
{
  private readonly NpgsqlDataSource _dataSource;

  public DatabaseService(NpgsqlDataSource dataSource)
  {
    _dataSource = dataSource;
  }

  public async Task InitializeAsync()
  {
    const string sql = """
      CREATE TABLE IF NOT EXISTS users (
        id BIGINT PRIMARY KEY,
        height INTEGER,
        weight NUMERIC,
        birth_date DATE,
        gender TEXT
      );

      ALTER TABLE users ALTER COLUMN id TYPE BIGINT USING id::BIGINT;
      ALTER TABLE users ADD COLUMN IF NOT EXISTS gender TEXT;
      ALTER TABLE users ADD COLUMN IF NOT EXISTS activity_level TEXT;
      ALTER TABLE users ADD COLUMN IF NOT EXISTS weight_goal TEXT;

      CREATE TABLE IF NOT EXISTS products (
        external_id BIGINT PRIMARY KEY,
        name TEXT NOT NULL,
        search_name TEXT NOT NULL,
        group_id BIGINT,
        calories NUMERIC,
        proteins NUMERIC,
        fats NUMERIC,
        carbohydrates NUMERIC
      );

      CREATE INDEX IF NOT EXISTS ix_products_search_name ON products (search_name);

      CREATE TABLE IF NOT EXISTS nutrients (
        id INTEGER PRIMARY KEY,
        name TEXT NOT NULL,
        unit TEXT
      );

      CREATE TABLE IF NOT EXISTS product_nutrients (
        product_id BIGINT NOT NULL REFERENCES products(external_id) ON DELETE CASCADE,
        nutrient_id INTEGER NOT NULL REFERENCES nutrients(id),
        amount_per_100g NUMERIC NOT NULL,
        PRIMARY KEY (product_id, nutrient_id)
      );

      CREATE TABLE IF NOT EXISTS product_nutrient_sync_status (
        product_id BIGINT PRIMARY KEY REFERENCES products(external_id) ON DELETE CASCADE,
        status TEXT NOT NULL,
        error TEXT,
        attempted_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
        fetched_at TIMESTAMPTZ
      );

      CREATE TABLE IF NOT EXISTS diary_entries (
        id BIGSERIAL PRIMARY KEY,
        user_id BIGINT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
        product_id BIGINT NOT NULL REFERENCES products(external_id),
        amount_grams NUMERIC NOT NULL CHECK (amount_grams > 0),
        entry_date DATE NOT NULL,
        meal_type TEXT NOT NULL CHECK (meal_type IN ('breakfast', 'lunch', 'dinner', 'snack1', 'snack2')),
        created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
      );

      CREATE INDEX IF NOT EXISTS ix_diary_entries_user_date
        ON diary_entries (user_id, entry_date, meal_type);

      CREATE TABLE IF NOT EXISTS nutrient_daily_norms (
        id BIGSERIAL PRIMARY KEY,
        nutrient_id INTEGER NOT NULL REFERENCES nutrients(id),
        gender TEXT,
        age_min INTEGER,
        age_max INTEGER,
        amount NUMERIC NOT NULL CHECK (amount > 0),
        reference_type TEXT NOT NULL DEFAULT '',
        unit_basis TEXT NOT NULL DEFAULT '',
        source TEXT NOT NULL DEFAULT '',
        CHECK (age_min IS NULL OR age_min >= 0),
        CHECK (age_max IS NULL OR age_max >= 0),
        CHECK (age_min IS NULL OR age_max IS NULL OR age_min <= age_max)
      );

      ALTER TABLE nutrient_daily_norms
        ADD COLUMN IF NOT EXISTS source TEXT NOT NULL DEFAULT '';
      ALTER TABLE nutrient_daily_norms
        ADD COLUMN IF NOT EXISTS reference_type TEXT NOT NULL DEFAULT '';
      ALTER TABLE nutrient_daily_norms
        ADD COLUMN IF NOT EXISTS unit_basis TEXT NOT NULL DEFAULT '';

      CREATE INDEX IF NOT EXISTS ix_nutrient_daily_norms_lookup
        ON nutrient_daily_norms (nutrient_id, gender, age_min, age_max);

      CREATE UNIQUE INDEX IF NOT EXISTS ux_nutrient_daily_norms_identity
        ON nutrient_daily_norms (
          nutrient_id,
          COALESCE(gender, ''),
          COALESCE(age_min, -1),
          COALESCE(age_max, -1)
        );

      DELETE FROM product_nutrients
      WHERE nutrient_id IN (
        SELECT id FROM nutrients WHERE name LIKE 'Неизвестный нутриент %'
      );

      DELETE FROM nutrient_daily_norms
      WHERE nutrient_id IN (
        SELECT id FROM nutrients WHERE name LIKE 'Неизвестный нутриент %'
      );

      DELETE FROM nutrients
      WHERE name LIKE 'Неизвестный нутриент %';
      """;

    await using var command = _dataSource.CreateCommand(sql);
    await command.ExecuteNonQueryAsync();
  }
}
