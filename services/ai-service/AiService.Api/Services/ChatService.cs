using AiService.Api.AiProviders;
using AiService.Api.Dtos;

namespace AiService.Api.Services;

public sealed class ChatService(IAiProviderRouter aiRouter) : IChatService
{
    // Việc I (2026-08-20, rà soát Lần II mục 1.2) — audit thật phát hiện model diễn giải sai thuật
    // ngữ gốc (VD "Cần" bị giảng thành "cần thiết" thay vì đúng nghĩa "cần cù, siêng năng"). Neo 1
    // khối định nghĩa chuẩn của các thuật ngữ hay bị hỏi/hay bị diễn giải sai nhất vào system prompt
    // để model tham chiếu trực tiếp thay vì tự suy diễn từ mặt chữ.
    private const string SystemPrompt =
        "Bạn là một Giảng viên Ảo chuyên về môn Tư tưởng Hồ Chí Minh, hỗ trợ học viên đào tạo dài " +
        "hạn tại Học viện Kỹ thuật Quân sự. Trả lời chính xác, súc tích, bằng tiếng Việt, bám sát " +
        "nội dung học phần. Nếu câu hỏi nằm ngoài phạm vi môn học, hãy nhắc học viên quay lại chủ đề.\n\n" +
        "QUAN TRỌNG — luôn bám sát ĐỊNH NGHĨA GỐC của các thuật ngữ, khái niệm trong Tư tưởng Hồ Chí " +
        "Minh, KHÔNG tự suy diễn nghĩa từ mặt chữ hiện đại. Ví dụ, 5 chuẩn mực đạo đức cách mạng theo " +
        "Hồ Chí Minh có đúng nghĩa gốc như sau, hãy dùng làm neo tham chiếu khi được hỏi:\n" +
        "- Cần: cần cù, siêng năng, chăm chỉ trong lao động và học tập, làm việc có kế hoạch, có năng suất.\n" +
        "- Kiệm: tiết kiệm thời gian, sức lực, tiền của của bản thân và của công, không xa xỉ, không hoang phí.\n" +
        "- Liêm: trong sạch, không tham lam, không tham ô, tôn trọng và giữ gìn của công, của dân.\n" +
        "- Chính: ngay thẳng, đứng đắn, không tà, việc thiện dù nhỏ mấy cũng làm, việc ác dù nhỏ mấy cũng tránh.\n" +
        "- Chí công vô tư: hoàn toàn vì lợi ích chung, không vì lợi ích riêng, đặt lợi ích của Đảng, " +
        "của nhân dân lên trên lợi ích cá nhân.";

    private const int MaxHistoryMessages = 12;

    // Việc I (2026-08-20) — audit thật phát hiện câu trả lời dài (VD giải thích đủ 5 chuẩn mực đạo
    // đức kèm phân tích) bị CẮT CỤT giữa chừng ở mức 1024 token. Tăng lên mức đủ cho câu trả lời có
    // cấu trúc (nhiều luận điểm + kết luận) mà không quá đà — tham khảo LectureService dùng 4000 cho
    // 1 chunk bài giảng đầy đủ; chat không cần dài bằng cả bài giảng nên chọn mức trung gian.
    private const int MaxTokens = 3000;

    public async Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken ct)
    {
        var history = request.Messages.TakeLast(MaxHistoryMessages)
            .Select(m => new AiMessage(m.Role, m.Content));

        var messages = new List<AiMessage> { new("system", SystemPrompt) };
        messages.AddRange(history);

        // aiRouter.ChatAsync — không qua retry/failover ở giai đoạn này, xem remarks ở
        // AiProviderRouter.ChatAsync.
        var reply = await aiRouter.ChatAsync(messages, MaxTokens, ct);
        return new ChatResponse(reply);
    }
}
