public class AddDataUser
{
  public AddDataUserStep Step {get; set;} = AddDataUserStep.AddHeight;
  public int? Height { get; set; } = null;
  public decimal? Weight { get; set; } = null;
  public DateOnly? BirthDate { get; set; } = null;
  public string? Gender { get; set; } = null;

  public AddDataUser(int? height = null, decimal? weight = null, DateOnly? birthDate = null)
  {
    Height = height;
    Weight = weight;
    BirthDate = birthDate;
  }

}