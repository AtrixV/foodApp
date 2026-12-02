class UserStateService
{
  private sealed class UserInteraction
  {
    public UserState State { get; set; }
    public long? SelectedProductId { get; set; }
    public decimal? AmountGrams { get; set; }
    public long? SelectedEntryId { get; set; }
    public DateOnly DiaryDate { get; set; } = DateOnly.FromDateTime(DateTime.Today);
    public bool ShowMicronutrients { get; set; }
  }

  private readonly Dictionary<long, UserInteraction> _interactions = new();

  public void SetState(long userId, UserState state)
  {
    GetInteraction(userId).State = state;
  }

  public UserState GetState(long userId)
  {
    return _interactions.TryGetValue(userId, out var interaction) ? interaction.State : UserState.None;
  }

  public void SetSelectedProduct(long userId, long productId)
  {
    GetInteraction(userId).SelectedProductId = productId;
  }

  public long? GetSelectedProduct(long userId) =>
    _interactions.TryGetValue(userId, out var interaction) ? interaction.SelectedProductId : null;

  public void SetAmount(long userId, decimal amount) => GetInteraction(userId).AmountGrams = amount;

  public decimal? GetAmount(long userId) =>
    _interactions.TryGetValue(userId, out var interaction) ? interaction.AmountGrams : null;

  public void SetSelectedEntry(long userId, long entryId)
  {
    GetInteraction(userId).SelectedEntryId = entryId;
  }

  public long? GetSelectedEntry(long userId) =>
    _interactions.TryGetValue(userId, out var interaction) ? interaction.SelectedEntryId : null;

  public void SetDiaryDate(long userId, DateOnly date)
  {
    GetInteraction(userId).DiaryDate = date;
  }

  public DateOnly GetDiaryDate(long userId) =>
    _interactions.TryGetValue(userId, out var interaction)
      ? interaction.DiaryDate
      : DateOnly.FromDateTime(DateTime.Today);

  public void SetShowMicronutrients(long userId, bool show)
  {
    GetInteraction(userId).ShowMicronutrients = show;
  }

  public bool GetShowMicronutrients(long userId) =>
    _interactions.TryGetValue(userId, out var interaction) && interaction.ShowMicronutrients;

  public void RemoveState(long userId)
  {
    _interactions.Remove(userId);
  }

  private UserInteraction GetInteraction(long userId)
  {
    if (!_interactions.TryGetValue(userId, out var interaction))
    {
      interaction = new UserInteraction();
      _interactions.Add(userId, interaction);
    }

    return interaction;
  }
}