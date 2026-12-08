using QuizService.Api.Dtos;

namespace QuizService.Api.Services;

public interface IEssayQuestionService
{
    Task<IReadOnlyList<EssayQuestionResponse>> ListAsync(string? chapter, CancellationToken ct);
    Task<IReadOnlyList<EssayQuestionPracticeResponse>> ListForPracticeAsync(string? chapter, Guid? callerLopId, CancellationToken ct);
    Task<EssayQuestionResponse> CreateAsync(CreateEssayQuestionRequest request, Guid createdBy, string callerRole, CancellationToken ct);
    Task<EssayQuestionResponse> UpdateAsync(Guid id, UpdateEssayQuestionRequest request, CancellationToken ct);
    Task DeleteAsync(Guid id, CancellationToken ct);
    Task<EssayQuestionResponse> TogglePublishAsync(Guid id, CancellationToken ct);
    Task<EssayQuestionResponse> UpdateLopVisibilityAsync(Guid id, List<Guid> lopIds, string callerRole, CancellationToken ct);
}
