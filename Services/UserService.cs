using Npgsql;
using NpgsqlTypes;

public sealed class UserService
{
  private readonly NpgsqlDataSource _dataSource;

  public UserService(NpgsqlDataSource dataSource)
  {
    _dataSource = dataSource;

  }

  public async Task<User> GetUserAsync(long id)
  {
    await using (var insert = _dataSource.CreateCommand(
      "INSERT INTO users (id) VALUES ($1) ON CONFLICT (id) DO NOTHING"))
    {
      insert.Parameters.Add(new NpgsqlParameter<long> { TypedValue = id });
      await insert.ExecuteNonQueryAsync();
    }

    await using var command = _dataSource.CreateCommand(
      """
      SELECT id, height, weight, birth_date, gender, activity_level, weight_goal
      FROM users
      WHERE id = $1
      """);
    command.Parameters.Add(new NpgsqlParameter<long> { TypedValue = id });

    await using var reader = await command.ExecuteReaderAsync();
    if (!await reader.ReadAsync())
      throw new InvalidOperationException($"User {id} could not be loaded after being created.");

    return new User(
      reader.GetInt64(0),
      reader.IsDBNull(1) ? null : reader.GetInt32(1),
      reader.IsDBNull(2) ? null : reader.GetDecimal(2),
      reader.IsDBNull(3) ? null : DateOnly.FromDateTime(reader.GetDateTime(3)),
      reader.IsDBNull(4) ? null : reader.GetString(4),
      reader.IsDBNull(5) ? null : reader.GetString(5),
      reader.IsDBNull(6) ? null : reader.GetString(6));
  }

  public async Task SaveProfileAsync(User user)
  {
    await using var command = _dataSource.CreateCommand(
      """
      INSERT INTO users (id, height, weight, birth_date, gender, activity_level, weight_goal)
      VALUES ($1, $2, $3, $4, $5, $6, $7)
      ON CONFLICT (id) DO UPDATE SET
        height = EXCLUDED.height,
        weight = EXCLUDED.weight,
        birth_date = EXCLUDED.birth_date,
        gender = EXCLUDED.gender,
        activity_level = EXCLUDED.activity_level,
        weight_goal = EXCLUDED.weight_goal
      """);

    command.Parameters.Add(new NpgsqlParameter<long> { TypedValue = user.Id });
    command.Parameters.Add(new NpgsqlParameter<int?> { TypedValue = user.Height });
    command.Parameters.Add(new NpgsqlParameter<decimal?> { TypedValue = user.Weight });
    command.Parameters.Add(new NpgsqlParameter<DateOnly?> { TypedValue = user.BirthDate });
    command.Parameters.Add(new NpgsqlParameter<string?> { TypedValue = user.Gender, NpgsqlDbType = NpgsqlDbType.Text });
    command.Parameters.Add(new NpgsqlParameter<string?> { TypedValue = user.ActivityLevel, NpgsqlDbType = NpgsqlDbType.Text });
    command.Parameters.Add(new NpgsqlParameter<string?> { TypedValue = user.WeightGoal, NpgsqlDbType = NpgsqlDbType.Text });
    await command.ExecuteNonQueryAsync();
  }
}