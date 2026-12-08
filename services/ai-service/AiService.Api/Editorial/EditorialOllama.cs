using System.Net;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using AiService.Api.AiProviders;

namespace AiService.Api.Editorial;

internal sealed class EditorialOllama(HttpClient client, IConfiguration config, ILogger<EditorialOllama> logger)
{
    private const string DefaultModel = "gemma4:26b-a4b-it-q4_K_M";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public async Task<T> CompleteAsync<T>(string instructions, object input, object schema, int maxTokens, CancellationToken ct)
    {
        var baseUrl = config["Editorial:Ollama:BaseUrl"] ?? "http://127.0.0.1:11434";
        if (!Uri.TryCreate(baseUrl.TrimEnd('/') + "/api/chat", UriKind.Absolute, out var address) ||
            address.Scheme is not ("http" or "https"))
            throw Failure("Địa chỉ máy chủ Ollama chưa hợp lệ.");

        var model = config["Editorial:Ollama:Model"] ?? DefaultModel;
        var context = config.GetValue("Editorial:Ollama:ContextLength", 65_536);
        var messages = new[]
        {
            new { role = "system", content = instructions },
            new { role = "user", content = JsonSerializer.Serialize(input, Json) }
        };
        var body = new
        {
            model,
            messages,
            format = schema,
            stream = false,
            think = false,
            truncate = false,
            shift = false,
            options = new { temperature = 0, num_ctx = context, num_predict = maxTokens }
        };

        try
        {
            using var response = await client.PostAsJsonAsync(address, body, Json, ct);
            if (response.StatusCode == HttpStatusCode.NotFound)
                throw Failure($"Ollama chưa có mô hình {model}. Quản trị viên cần tải đúng mô hình trên máy chủ.");
            if (response.StatusCode == HttpStatusCode.ServiceUnavailable)
                throw Failure("Ollama đang bận hoặc chưa tải được mô hình vào bộ nhớ. Vui lòng thử lại sau.");
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Ollama returned HTTP {StatusCode} for {Model}", (int)response.StatusCode, model);
                throw Failure("Ollama chưa thể xử lý yêu cầu. Vui lòng thử lại hoặc liên hệ quản trị viên.");
            }

            var reply = await response.Content.ReadFromJsonAsync<OllamaReply>(Json, ct);
            if (reply is { Done: true, DoneReason: "length" })
                throw Failure("Mô hình đã chạm giới hạn độ dài của phản hồi. Hãy chia văn bản thành các phần nhỏ hơn.");
            if (reply is { Done: true, Message.Content: { Length: > 0 } content } &&
                JsonSerializer.Deserialize<T>(content, Json) is { } value)
                return value;

            throw Failure("Ollama chưa tạo được câu trả lời hoàn chỉnh. Vui lòng thử lại.");
        }
        catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw Failure("Không kết nối được với Ollama hoặc yêu cầu đã hết thời gian. Kiểm tra dịch vụ Ollama trên máy chủ.");
        }
        catch (JsonException)
        {
            throw Failure("Mô hình Ollama trả về dữ liệu chưa đúng định dạng. Vui lòng thử lại.");
        }
    }

    private static AiProviderPermanentException Failure(string message) => new("ollama", message);

    private sealed record OllamaReply(
        bool Done, [property: JsonPropertyName("done_reason")] string? DoneReason, OllamaMessage? Message);
    private sealed record OllamaMessage(string? Content);
}
