public class AddDataUser
{
  public AddDataUserStep Step {get; set;} = AddDataUserStep.AddHeight;
  public int? Height { get; set; } = null;
  public decimal? Weight { get; set; } = null;
  public DateOnly? BirthDate { get; set; } = null;
  public string? Gender { get; set; } = null;
  public bool GenderSelected { get; set; }
  public string? ActivityLevel { get; set; }
  public string? WeightGoal { get; set; }

  public AddDataUser(
    int? height = null,
    decimal? weight = null,
    DateOnly? birthDate = null,
    string? gender = null,
    string? activityLevel = null,
    string? weightGoal = null)
  {
    Height = height;
    Weight = weight;
    BirthDate = birthDate;
    Gender = gender;
    GenderSelected = gender is not null;
    ActivityLevel = activityLevel;
    WeightGoal = weightGoal;
  }
}