using QuizService.Api.Dtos;

namespace QuizService.Api.Services;

public interface IQuestionService
{
    Task<IReadOnlyList<QuestionResponse>> ListAsync(string? chapter, CancellationToken ct);

    /// <summary>callerLopId = Lớp của người gọi (null nếu chưa gán Lớp) — Việc 8: câu hỏi có phạm
    /// vi giới hạn chỉ hiện nếu khớp đúng Lớp này; câu hỏi toàn hệ thống luôn hiện.</summary>
    Task<IReadOnlyList<QuizQuestionResponse>> ListForPracticeAsync(string? chapter, Guid? callerLopId, CancellationToken ct);

    Task<QuestionResponse> CreateAsync(CreateQuestionRequest request, Guid createdBy, string callerRole, CancellationToken ct);
    Task<QuestionResponse> UpdateAsync(Guid id, UpdateQuestionRequest request, CancellationToken ct);
    Task DeleteAsync(Guid id, CancellationToken ct);
    Task<QuestionResponse> TogglePublishAsync(Guid id, CancellationToken ct);

    /// <summary>Việc 8 — sửa lại phạm vi hiển thị của 1 câu hỏi đã có (kể cả câu tạo trước Việc 8).</summary>
    Task<QuestionResponse> UpdateLopVisibilityAsync(Guid id, List<Guid> lopIds, string callerRole, CancellationToken ct);
}
