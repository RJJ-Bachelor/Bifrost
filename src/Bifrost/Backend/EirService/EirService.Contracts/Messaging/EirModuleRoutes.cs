namespace EirService.Contracts.Messaging;

public static class EirModuleRoutes
{
    public const string SessionUpdated = "eir.session.updated";
    public const string FaqAnswerRecorded = "eir.faq.answer-recorded";
    public const string DeleteSessionParticipants = "eir.participants.delete-session";
    public const string DeleteSessionFaqs = "eir.knowledgebase.delete-session";

    // Retained to drain persisted commands created before versioned event contracts.
    public const string FaqAnswered = "eir.faq.answered";
    public const string SessionChanged = "eir.session.changed";
}
