namespace TalentPipeline.Feedback;

// The survey window and reminder schedule every survey type shares. Submissions are final.
public static class SurveyPolicy
{
    public static readonly TimeSpan Window = TimeSpan.FromDays(7);
    public static readonly TimeSpan FirstReminder = TimeSpan.FromDays(2);
    public static readonly TimeSpan SecondReminder = TimeSpan.FromDays(5);
}
