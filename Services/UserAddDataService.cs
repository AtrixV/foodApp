public class UserAddDataService
{
  private readonly Dictionary<long, AddDataUser> _userAddData = new();

  public void CreateRecord(
    long userId,
    int? height = null,
    decimal? weight = null,
    DateOnly? birthDate = null,
    string? gender = null,
    string? activityLevel = null,
    string? weightGoal = null)
  {
    _userAddData[userId] = new AddDataUser(height, weight, birthDate, gender, activityLevel, weightGoal);
  }

  public void AddHeight(long userId, int height)
  {
    _userAddData[userId].Height = height;
  }
  public void AddWeight(long userId, decimal weight)
  {
    _userAddData[userId].Weight = weight;
  }
  public void AddBirthDate(long userId, DateOnly birthDate)
  {
    _userAddData[userId].BirthDate = birthDate;
  }

  public void AddGender(long userId, string? gender)
  {
    _userAddData[userId].Gender = gender;
    _userAddData[userId].GenderSelected = true;
  }

  public void AddActivityLevel(long userId, string activityLevel)
  {
    _userAddData[userId].ActivityLevel = activityLevel;
  }

  public void AddWeightGoal(long userId, string weightGoal)
  {
    _userAddData[userId].WeightGoal = weightGoal;
  }

  public void SetStep(long userId, AddDataUserStep step)
  {
    _userAddData[userId].Step = step;
  }

  public AddDataUserStep GetUserStep(long userId)
  {
    return _userAddData[userId].Step;
  }

  public AddDataUser GetDataUser(long userId)
  {
    return _userAddData[userId];
  }

  public void RemoveRecord(long userId)
  {
    _userAddData.Remove(userId);
  }
}