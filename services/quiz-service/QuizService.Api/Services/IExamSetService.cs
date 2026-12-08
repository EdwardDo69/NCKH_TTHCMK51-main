using QuizService.Api.Dtos;

namespace QuizService.Api.Services;

public interface IExamSetService
{
    Task<ExamSetResponse> GenerateAsync(GenerateExamSetVersionsRequest request, Guid createdBy, string callerRole, CancellationToken ct);

    /// <summary>Việc 5 — "Bộ đề VĐ mới" từ ngân hàng câu hỏi vấn đáp có sẵn (không sinh AI mới).</summary>
    Task<ExamSetResponse> GenerateOralAsync(GenerateOralExamSetVersionsRequest request, Guid createdBy, string callerRole, CancellationToken ct);
    Task<IReadOnlyList<ExamSetSummaryResponse>> ListAsync(CancellationToken ct);
    Task<ExamSetResponse> GetByIdAsync(Guid id, CancellationToken ct);

    /// <summary>Xuất bản CẢ MÃ ĐỀ — set IsPublishedForPractice=true cho mọi Question thuộc
    /// ExamVersion này, và ExamVersion.IsPublished=true.</summary>
    Task<int> PublishVersionAsync(Guid versionId, CancellationToken ct);

    /// <summary>Hủy xuất bản cả mã đề (thêm sau audit Việc 1, cần cho lối thoát khỏi lỗi 409 khi
    /// chặn xóa câu hỏi thuộc mã đề đã publish). Không unpublish nhầm câu vẫn hợp lệ ở mã đề khác.</summary>
    Task<int> UnpublishVersionAsync(Guid versionId, CancellationToken ct);

    /// <summary>Việc 8 — sửa lại phạm vi hiển thị của 1 mã đề đã có.</summary>
    Task<ExamVersionResponse> UpdateVersionLopVisibilityAsync(Guid versionId, List<Guid> lopIds, string callerRole, CancellationToken ct);
}
