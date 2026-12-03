public sealed class User
{
  public long Id { get; }
  public int? Height { get; }

  public decimal? Weight { get; }
  public DateOnly? BirthDate { get; }
  public string? Gender { get; }
  public string? ActivityLevel { get; }
  public string? WeightGoal { get; }

  public decimal? BMI
  {
    get
    {
      if (!Height.HasValue || !Weight.HasValue || Height.Value <= 0)
        return null;

      decimal height = Height.Value / 100m;
      return Math.Round(Weight.Value / (height * height), 2);
    }
  }

  public int? Age
  {
    get
    {
      if (!BirthDate.HasValue || BirthDate.Value > DateOnly.FromDateTime(DateTime.Today))
        return null;
      DateOnly today = DateOnly.FromDateTime(DateTime.Today);
      int age = today.Year - BirthDate.Value.Year;

      if (today < BirthDate.Value.AddYears(age))
        return age - 1;

      return age;
    }
  }

  public User(
    long id,
    int? height = null,
    decimal? weight = null,
    DateOnly? birthDate = null,
    string? gender = null,
    string? activityLevel = null,
    string? weightGoal = null)
  {
    Id = id;
    Height = height;
    Weight = weight;
    BirthDate = birthDate;
    Gender = gender;
    ActivityLevel = activityLevel;
    WeightGoal = weightGoal;
  }
}