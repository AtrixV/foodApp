public static class NutritionNormCalculator
{
  private static readonly IReadOnlyDictionary<string, decimal> AdultMaleActivity =
    new Dictionary<string, decimal>
    {
      ["sedentary"] = 1.00m,
      ["light"] = 1.11m,
      ["moderate"] = 1.25m,
      ["high"] = 1.48m
    };

  private static readonly IReadOnlyDictionary<string, decimal> AdultFemaleActivity =
    new Dictionary<string, decimal>
    {
      ["sedentary"] = 1.00m,
      ["light"] = 1.12m,
      ["moderate"] = 1.27m,
      ["high"] = 1.45m
    };

  private static readonly IReadOnlyDictionary<string, decimal> YouthMaleActivity =
    new Dictionary<string, decimal>
    {
      ["sedentary"] = 1.00m,
      ["light"] = 1.13m,
      ["moderate"] = 1.26m,
      ["high"] = 1.42m
    };

  private static readonly IReadOnlyDictionary<string, decimal> YouthFemaleActivity =
    new Dictionary<string, decimal>
    {
      ["sedentary"] = 1.00m,
      ["light"] = 1.16m,
      ["moderate"] = 1.31m,
      ["high"] = 1.56m
    };

  public static NutritionTargets? Calculate(User user)
  {
    if (user.Age is not int age || age < 3 ||
        user.Height is not int height || height <= 0 ||
        user.Weight is not decimal weight || weight <= 0 ||
        user.Gender is not ("male" or "female") ||
        user.ActivityLevel is null ||
        user.WeightGoal is null)
      return null;

    bool male = user.Gender == "male";
    decimal heightMeters = height / 100m;
    decimal activityAdjustment = age <= 18 ? 25m : 0m;
    decimal energy;

    if (age <= 18)
    {
      if (user.WeightGoal != "maintain")
        return null;

      decimal pa = (male ? YouthMaleActivity : YouthFemaleActivity)
        .GetValueOrDefault(user.ActivityLevel);
      if (pa == 0)
        return null;

      energy = male
        ? 88.5m - 61.9m * age + pa * (26.7m * weight + 903m * heightMeters) + activityAdjustment
        : 135.3m - 30.8m * age + pa * (10m * weight + 934m * heightMeters) + activityAdjustment;
    }
    else
    {
      if (user.WeightGoal is not ("lose" or "gain" or "maintain"))
        return null;

      decimal pa = (male ? AdultMaleActivity : AdultFemaleActivity)
        .GetValueOrDefault(user.ActivityLevel);
      if (pa == 0)
        return null;

      energy = male
        ? 662m - 9.53m * age + pa * (15.91m * weight + 539.6m * heightMeters)
        : 354m - 6.91m * age + pa * (9.36m * weight + 726m * heightMeters);

      energy += user.WeightGoal switch
      {
        "lose" => -300m,
        "gain" => 300m,
        _ => 0m
      };
    }

    if (energy <= 0)
      return null;

    energy = Math.Round(energy / 10m, MidpointRounding.AwayFromZero) * 10m;
    return new NutritionTargets(
      energy,
      Math.Round(energy * 0.15m / 4m, 0),
      Math.Round(energy * 0.30m / 9m, 0),
      Math.Round(energy * 0.55m / 4m, 0),
      Math.Round(energy * 0.10m / 9m, 1),
      Math.Round(energy * 0.01m / 9m, 1),
      Math.Round(energy * 0.1m * 0.004184m, 2),
      Math.Round(energy * 1.6m * 0.004184m, 1),
      Math.Round(energy * 0.10m / 9m, 1));
  }
}
