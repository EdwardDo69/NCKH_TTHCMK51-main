using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using QuizService.Api.Dtos;
using Shared.Infrastructure.Common;
using Xunit;

namespace QuizService.Tests.Integration;

public sealed class EssayQuestionAndSourceTests : IClassFixture<QuizApiFactory>
{
    private readonly QuizApiFactory _factory;
    private readonly HttpClient _client;

    public EssayQuestionAndSourceTests(QuizApiFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    private static HttpRequestMessage WithAuth(HttpMethod method, string url, string token)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    // ── Question.SourceType / SourceMaterialId ──

    [Fact]
    public async Task Creating_a_question_without_source_fields_defaults_to_manual()
    {
        var request = WithAuth(HttpMethod.Post, "/api/v1/quiz/questions", TestTokens.Teacher());
        request.Content = JsonContent.Create(new CreateQuestionRequest("1", "Câu hỏi thường?", "A", "B", "C", "D", 0, null));

        var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<QuestionResponse>>();
        Assert.Equal("Manual", body!.Data!.SourceType);
        Assert.Null(body.Data.SourceMaterialId);
    }

    [Fact]
    public async Task Creating_a_question_with_ai_generated_source_persists_and_lists_it()
    {
        var materialId = Guid.NewGuid();
        var request = WithAuth(HttpMethod.Post, "/api/v1/quiz/questions", TestTokens.Teacher());
        request.Content = JsonContent.Create(new CreateQuestionRequest(
            "1 (source test)", "Câu hỏi AI sinh?", "A", "B", "C", "D", 1, "giải thích",
            SourceType: "AiGenerated", SourceMaterialId: materialId));

        var response = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = (await response.Content.ReadFromJsonAsync<ApiResponse<QuestionResponse>>())!.Data!;
        Assert.Equal("AiGenerated", created.SourceType);
        Assert.Equal(materialId, created.SourceMaterialId);

        var listRequest = WithAuth(HttpMethod.Get, "/api/v1/quiz/questions?chapter=1%20(source%20test)", TestTokens.Teacher());
        var listResponse = await _client.SendAsync(listRequest);
        var list = (await listResponse.Content.ReadFromJsonAsync<ApiResponse<List<QuestionResponse>>>())!.Data!;
        var found = Assert.Single(list, q => q.Id == created.Id);
        Assert.Equal("AiGenerated", found.SourceType);
        Assert.Equal(materialId, found.SourceMaterialId);
    }

    [Fact]
    public async Task Invalid_source_type_is_rejected()
    {
        var request = WithAuth(HttpMethod.Post, "/api/v1/quiz/questions", TestTokens.Teacher());
        request.Content = JsonContent.Create(new CreateQuestionRequest(
            "1", "Câu hỏi?", "A", "B", "C", "D", 0, null, SourceType: "NotARealSourceType"));

        var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ── EssayQuestion CRUD + RBAC ──

    [Fact]
    public async Task Student_cannot_create_essay_question()
    {
        var request = WithAuth(HttpMethod.Post, "/api/v1/quiz/essay-questions", TestTokens.Student());
        request.Content = JsonContent.Create(new CreateEssayQuestionRequest("1", "Trình bày...", "Gợi ý"));

        var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Unauthenticated_cannot_list_essay_question_bank()
    {
        var response = await _client.GetAsync("/api/v1/quiz/essay-questions");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Teacher_can_create_update_and_delete_an_essay_question()
    {
        var createRequest = WithAuth(HttpMethod.Post, "/api/v1/quiz/essay-questions", TestTokens.Teacher());
        createRequest.Content = JsonContent.Create(new CreateEssayQuestionRequest("2 (crud test)", "Trình bày quan điểm...", "Gợi ý đáp án"));
        var createResponse = await _client.SendAsync(createRequest);
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        var created = (await createResponse.Content.ReadFromJsonAsync<ApiResponse<EssayQuestionResponse>>())!.Data!;
        Assert.Equal("Manual", created.SourceType);

        var updateRequest = WithAuth(HttpMethod.Put, $"/api/v1/quiz/essay-questions/{created.Id}", TestTokens.Teacher());
        updateRequest.Content = JsonContent.Create(new UpdateEssayQuestionRequest("2 (crud test)", "Trình bày quan điểm đã sửa...", "Gợi ý đã sửa"));
        var updateResponse = await _client.SendAsync(updateRequest);
        Assert.Equal(HttpStatusCode.OK, updateResponse.StatusCode);
        var updated = (await updateResponse.Content.ReadFromJsonAsync<ApiResponse<EssayQuestionResponse>>())!.Data!;
        Assert.Equal("Trình bày quan điểm đã sửa...", updated.QuestionText);

        var deleteRequest = WithAuth(HttpMethod.Delete, $"/api/v1/quiz/essay-questions/{created.Id}", TestTokens.Teacher());
        var deleteResponse = await _client.SendAsync(deleteRequest);
        Assert.Equal(HttpStatusCode.OK, deleteResponse.StatusCode);
    }

    [Fact]
    public async Task Practice_endpoint_never_exposes_suggested_answer()
    {
        var createRequest = WithAuth(HttpMethod.Post, "/api/v1/quiz/essay-questions", TestTokens.Teacher());
        createRequest.Content = JsonContent.Create(new CreateEssayQuestionRequest("3 (practice test)", "Câu hỏi tự luận bí mật?", "Đáp án bí mật tuyệt đối"));
        await _client.SendAsync(createRequest);

        var practiceRequest = WithAuth(HttpMethod.Get, "/api/v1/quiz/essay-questions/practice?chapter=3%20(practice%20test)", TestTokens.Student());
        var practiceResponse = await _client.SendAsync(practiceRequest);
        var raw = await practiceResponse.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, practiceResponse.StatusCode);
        Assert.DoesNotContain("Đáp án bí mật tuyệt đối", raw);
        Assert.DoesNotContain("suggestedAnswer", raw, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Essay_question_created_with_ai_generated_source_persists_material_link()
    {
        var materialId = Guid.NewGuid();
        var request = WithAuth(HttpMethod.Post, "/api/v1/quiz/essay-questions", TestTokens.Teacher());
        request.Content = JsonContent.Create(new CreateEssayQuestionRequest(
            "4 (source test)", "Câu hỏi AI sinh từ tài liệu?", "Gợi ý", SourceType: "AiGenerated", SourceMaterialId: materialId));

        var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<EssayQuestionResponse>>();
        Assert.Equal("AiGenerated", body!.Data!.SourceType);
        Assert.Equal(materialId, body.Data.SourceMaterialId);
    }
}
