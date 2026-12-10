namespace TalentPipeline.Contacts;

// Role is the participant's pilot role (Student or Mentor). Relationship is CurrentMentor or CurrentMentee for a
// participant's own match and null in administrator views.
public sealed record DirectoryContact(Guid UserId, string Name, string Role, string Email, string? Relationship);
