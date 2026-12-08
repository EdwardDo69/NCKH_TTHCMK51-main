using QuizService.Api.Dtos;

namespace QuizService.Api.Services;

public interface IOralQuestionService
{
    Task<IReadOnlyList<OralQuestionResponse>> ListAsync(string? chapter, CancellationToken ct);

    /// <summary>Việc 4.4 Phần A — callerLopId lọc theo Lớp của người gọi (null = học viên chưa gán
    /// Lớp, chỉ thấy câu toàn hệ thống), cùng công thức với QuestionService.ListForPracticeAsync.</summary>
    Task<IReadOnlyList<OralQuestionPracticeResponse>> ListForPracticeAsync(string? chapter, Guid? callerLopId, CancellationToken ct);

    Task<OralQuestionResponse> CreateAsync(CreateOralQuestionRequest request, Guid createdBy, string callerRole, CancellationToken ct);
    Task<OralQuestionResponse> UpdateAsync(Guid id, UpdateOralQuestionRequest request, CancellationToken ct);
    Task DeleteAsync(Guid id, CancellationToken ct);

    /// <summary>Việc 4.4 Phần A — song song QuestionService.UpdateLopVisibilityAsync, xem remarks ở đó.</summary>
    Task<OralQuestionResponse> UpdateLopVisibilityAsync(Guid id, List<Guid> lopIds, string callerRole, CancellationToken ct);
}
