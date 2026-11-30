namespace MainCore.Notifications
{
    public sealed record FarmOasisScheduleCompleted(AccountId AccountId, bool Succeeded, string Message)
        : IAccountNotification;
}
