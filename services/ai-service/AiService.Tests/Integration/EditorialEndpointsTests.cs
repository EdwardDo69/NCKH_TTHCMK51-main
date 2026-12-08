using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AiService.Api.Editorial;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Shared.Infrastructure.Common;

namespace AiService.Tests.Integration;

public sealed class EditorialEndpointsTests
{
    private const string Prefix = "/api/v1/ai/editorial";
    private const string Citation = "Công tác kiểm tra phải bảo đảm tính công khai và minh bạch";
    private const string Uncredited = "Các đơn vị cần hoàn thiện quy trình để bảo đảm trách nhiệm giải trình";
    private const string WordingQuote = "Không thể thay thế chứng cứ bằng suy đoán.";

    static EditorialEndpointsTests()
    {
        Environment.SetEnvironmentVariable("Jwt__SigningKey",
            Environment.GetEnvironmentVariable("Jwt__SigningKey") ?? "dev-only-signing-key-do-not-use-in-production-min-32-chars");
    }

    [Fact]
    public void Overlap_keeps_every_match_in_article_order_after_the_first_forty()
    {
        var spans = Enumerable.Range(0, 43)
            .Select(index => string.Join(' ', Enumerable.Range(0, 8).Select(word => $"tu{index}x{word}")))
            .ToArray();
        var body = new EditorialText(string.Join(" ngatnguon\n", spans));
        var article = new EditorialText(string.Join(" ngatbai\n", spans));
        var info = new SourceInfo(Guid.NewGuid(), "Tài liệu mẫu", "mau.docx", "reference", null, 0, DateTimeOffset.UtcNow);
        var source = new IndexedSource(new StoredSource(info, ""), body);
        var library = new LibrarySnapshot([source], new ReviewThresholds(30, 20));

        var result = OverlapChecker.Check(article, library, [], CancellationToken.None);

        Assert.Equal(spans, result.Matches.Select(match => match.Quote));
        Assert.False(result.ResultsLimited);
        Assert.False(result.SearchIncomplete);
    }

    [Fact]
    public async Task Student_can_review_short_text_but_cannot_write_teacher_library()
    {
        await using var factory = new EditorialFactory();
        using var student = Client(factory, TestTokens.Student());
        using var upload = Upload(Citation);
        using var rejected = await student.PostAsync(Prefix + "/sources", upload);
        Assert.Equal(HttpStatusCode.Forbidden, rejected.StatusCode);
        using var deniedSettings = await student.PutAsJsonAsync(Prefix + "/sources/thresholds", new ReviewThresholds(20, 10));
        Assert.Equal(HttpStatusCode.Forbidden, deniedSettings.StatusCode);

        using var form = new MultipartFormDataContent { { new StringContent("Cần thẩm định bài viết."), "text" } };
        using var reviewed = await student.PostAsync(Prefix + "/review", form);
        var result = await ReadAsync<EditorialReview>(reviewed);
        Assert.Equal("insufficient", Assert.Single(result.Articles).Genre);
        Assert.Null(result.Articles[0].Overlap.UncreditedPercent);
    }

    [Fact]
    public async Task Pdf_indexing_reports_failure_in_the_background_and_keeps_status_private()
    {
        await using var factory = new EditorialFactory();
        using var teacher = Client(factory, TestTokens.Teacher());
        using var other = Client(factory, TestTokens.Teacher());
        using var student = Client(factory, TestTokens.Student());
        const string path = Prefix + "/sources/uploads";
        using var denied = new MultipartFormDataContent { { new StringContent("invalid PDF"), "file", "mau.pdf" } };
        using var forbidden = await student.PostAsync(path, denied);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        using var form = new MultipartFormDataContent
        {
            { new StringContent("invalid PDF"), "file", "mau.pdf" },
            { new StringContent("reference"), "kind" },
        };
        using var queued = await teacher.PostAsync(path, form);
        var job = await ReadAsync<SourceUploadStatus>(queued);
        Assert.Equal("queued", job.State);
        using var inaccessible = await other.GetAsync($"{path}/{job.Id}");
        Assert.Equal(HttpStatusCode.NotFound, inaccessible.StatusCode);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (job.State is "queued" or "reading")
        {
            await Task.Delay(25, timeout.Token);
            using var response = await teacher.GetAsync($"{path}/{job.Id}", timeout.Token);
            job = await ReadAsync<SourceUploadStatus>(response);
        }
        Assert.Equal("failed", job.State);
        Assert.False(string.IsNullOrWhiteSpace(job.Error));
        using var listed = await teacher.GetAsync(Prefix + "/sources");
        Assert.Empty((await ReadAsync<SourceLibrary>(listed)).Sources);
    }

    [Fact]
    public async Task Student_can_read_source_and_only_teacher_can_rename_or_download_it()
    {
        await using var factory = new EditorialFactory();
        using var teacher = Client(factory, TestTokens.Teacher());
        using var student = Client(factory, TestTokens.Student());
        using var upload = Upload(Citation);
        using var posted = await teacher.PostAsync(Prefix + "/sources", upload);
        var source = await ReadAsync<SourceInfo>(posted);
        var path = $"{Prefix}/sources/{source.Id}";

        using var listed = await student.GetAsync(Prefix + "/sources");
        var listedSource = Assert.Single((await ReadAsync<SourceLibrary>(listed)).Sources);
        Assert.Equal(source.Id, listedSource.Id);
        Assert.Equal(0, listedSource.ViewCount);
        using var read = await student.GetAsync(path);
        var firstRead = await ReadAsync<SourceDocument>(read);
        Assert.Contains(Citation, firstRead.Text);
        Assert.Equal(1, firstRead.ViewCount);
        using var download = await student.GetAsync(path + "/download");
        Assert.Equal(HttpStatusCode.Forbidden, download.StatusCode);
        var change = new SourceTitleUpdate("Tên văn kiện mới");
        using var denied = await student.PutAsJsonAsync(path + "/title", change);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using var invalid = await teacher.PutAsJsonAsync(path + "/title", new SourceTitleUpdate("   "));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var renamed = await teacher.PutAsJsonAsync(path + "/title", change);
        Assert.Equal(change.Title, (await ReadAsync<SourceInfo>(renamed)).Title);

        using var restarted = factory.WithWebHostBuilder(_ => { });
        using var restartedTeacher = Client(restarted, TestTokens.Teacher());
        using var duplicate = Upload(Citation);
        using var uploadedAgain = await restartedTeacher.PostAsync(Prefix + "/sources", duplicate);
        Assert.Equal(source.Id, (await ReadAsync<SourceInfo>(uploadedAgain)).Id);
        using var restartedStudent = Client(restarted, TestTokens.Student());
        using var reloaded = await restartedStudent.GetAsync(path);
        var document = await ReadAsync<SourceDocument>(reloaded);
        Assert.Equal(change.Title, document.Title);
        Assert.Contains(Citation, document.Text);
        Assert.Equal(2, document.ViewCount);
        using var counted = await restartedStudent.GetAsync(Prefix + "/sources");
        Assert.Equal(2, Assert.Single((await ReadAsync<SourceLibrary>(counted)).Sources).ViewCount);
    }

    [Fact]
    public async Task Teacher_can_delete_an_imported_source_and_it_stays_deleted_after_restart()
    {
        var importFolder = Directory.CreateTempSubdirectory("editorial-import-test-");
        try
        {
            using var document = Docx(Citation);
            var content = await document.ReadAsByteArrayAsync();
            var original = Path.Combine(importFolder.FullName, "van-kien.docx");
            await File.WriteAllBytesAsync(original, content);
            await using var factory = new EditorialFactory();
            using var first = WithImport();
            using var teacher = Client(first, TestTokens.Teacher());
            using var student = Client(first, TestTokens.Student());
            var prefix = Prefix + "/sources";
            using var listed = await teacher.GetAsync(prefix);
            var source = Assert.Single((await ReadAsync<SourceLibrary>(listed)).Sources);
            var path = $"{prefix}/{source.Id}";
            using var denied = await student.DeleteAsync(path);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            using var deleted = await teacher.DeleteAsync(path);
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
            using var unreadable = await student.GetAsync(path);
            Assert.Equal(HttpStatusCode.NotFound, unreadable.StatusCode);
            using var unavailable = await teacher.GetAsync(path + "/download");
            Assert.Equal(HttpStatusCode.NotFound, unavailable.StatusCode);
            var storage = first.Services.GetRequiredService<IConfiguration>()["Editorial:StoragePath"]!;
            var trash = Path.Combine(Path.GetDirectoryName(storage)!, "Thùng rác", source.Id.ToString("N"));
            Assert.False(Directory.Exists(Path.Combine(storage, source.Id.ToString("N"))));
            Assert.Equal(content, await File.ReadAllBytesAsync(Path.Combine(trash, "van-kien.docx")));
            Assert.Contains(Citation, await File.ReadAllTextAsync(Path.Combine(trash, "text.txt")));
            Assert.True(File.Exists(Path.Combine(trash, "source.json")));

            using var restarted = WithImport();
            using var restartedTeacher = Client(restarted, TestTokens.Teacher());
            using var reloaded = await restartedTeacher.GetAsync(prefix);
            Assert.Empty((await ReadAsync<SourceLibrary>(reloaded)).Sources);
            Assert.Equal(content, await File.ReadAllBytesAsync(original));

            using var upload = new MultipartFormDataContent
            {
                { new ByteArrayContent(content), "file", "van-kien.docx" },
                { new StringContent("reference"), "kind" },
            };
            using var uploaded = await restartedTeacher.PostAsync(prefix, upload);
            Assert.NotEqual(source.Id, (await ReadAsync<SourceInfo>(uploaded)).Id);

            WebApplicationFactory<Program> WithImport() => factory.WithWebHostBuilder(builder =>
                builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Editorial:ImportPath"] = importFolder.FullName,
                })));
        }
        finally
        {
            importFolder.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("CUỘC THI CHÍNH LUẬN\nChủ đề: NÂNG CAO CHẤT LƯỢNG\nĐÀO TẠO LÝ LUẬN CHÍNH TRỊ\nTác giả: Nguyễn Văn An",
        "NÂNG CAO CHẤT LƯỢNG ĐÀO TẠO LÝ LUẬN CHÍNH TRỊ")]
    [InlineData("NGHỊ QUYẾT\nĐại hội đại biểu toàn quốc lần thứ XIV của Đảng\nMở đầu\nNội dung văn kiện",
        "NGHỊ QUYẾT Đại hội đại biểu toàn quốc lần thứ XIV của Đảng")]
    public async Task Upload_automatically_sets_a_display_title_and_keeps_the_original_file(string text, string title)
    {
        await using var factory = new EditorialFactory();
        using var teacher = Client(factory, TestTokens.Teacher());
        using var upload = new MultipartFormDataContent { { Docx(text), "file", "ban-nhap-123.docx" }, { new StringContent("reference"), "kind" } };
        using var posted = await teacher.PostAsync(Prefix + "/sources", upload);
        var source = await ReadAsync<SourceInfo>(posted);
        Assert.Equal(title, source.Title);
        Assert.Equal("ban-nhap-123.docx", source.FileName);
        using var renamed = await teacher.PutAsJsonAsync($"{Prefix}/sources/{source.Id}/title", new SourceTitleUpdate("Tên đã chỉnh"));
        Assert.Equal("Tên đã chỉnh", (await ReadAsync<SourceInfo>(renamed)).Title);
        using var duplicate = new MultipartFormDataContent { { Docx(text), "file", source.FileName }, { new StringContent("reference"), "kind" } };
        using var uploadedAgain = await teacher.PostAsync(Prefix + "/sources", duplicate);
        Assert.Equal(source.Id, (await ReadAsync<SourceInfo>(uploadedAgain)).Id);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "chưa có mô hình")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "đang bận")]
    [InlineData(HttpStatusCode.OK, "giới hạn độ dài")]
    public async Task Ollama_failures_return_actionable_errors(HttpStatusCode status, string message)
    {
        await using var original = new EditorialFactory();
        using var factory = original.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.AddHttpClient<EditorialOllama>().ConfigurePrimaryHttpMessageHandler(() => new FailedModelHandler(status))));
        using var student = Client(factory, TestTokens.Student());
        using var response = await student.PostAsJsonAsync(Prefix + "/chat", new EditorialChatRequest("Xin chào.", []));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<ApiResponse<EditorialChatResponse>>();
        Assert.Contains(message, result!.Error!.Message);
    }

    [Fact]
    public async Task Uploaded_draft_is_used_for_followups_and_only_the_owner_can_reference_it()
    {
        await using var original = new EditorialFactory();
        using var factory = original.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.AddHttpClient<EditorialOllama>().ConfigurePrimaryHttpMessageHandler(() => new ModelHandler(new ModelReview([])))));
        using var owner = Client(factory, TestTokens.Student());
        using var originalFile = Docx($"Bài viết\n{WordingQuote}");
        var expectedFile = await originalFile.ReadAsByteArrayAsync();
        using var upload = new MultipartFormDataContent { { Docx($"Bài viết\n{WordingQuote}"), "file", "bai-cua-toi.docx" } };
        using var uploaded = await owner.PostAsync(Prefix + "/documents", upload);
        var document = await ReadAsync<DraftDocument>(uploaded);
        Assert.Equal("bai-cua-toi.docx", document.FileName);

        var question = new EditorialChatRequest("Trong bài này cần sửa đoạn nào?", [], document.Id, SaveConversation: true);
        using var response = await owner.PostAsJsonAsync(Prefix + "/chat", question);
        var answer = await ReadAsync<EditorialChatResponse>(response);
        Assert.Equal(document, answer.Document);
        Assert.Equal(new DraftExcerpt(WordingQuote, 2, 2), Assert.Single(answer.DraftExcerpts));

        using var other = Client(factory, TestTokens.Student());
        using var denied = await other.PostAsJsonAsync(Prefix + "/chat", question);
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        var path = $"{Prefix}/conversations/{answer.Conversation!.Id}/documents/{document.Id}";
        using var read = await owner.GetAsync(path);
        Assert.Contains(WordingQuote, (await ReadAsync<SourceDocument>(read)).Text);
        using var downloaded = await owner.GetAsync(path + "/download");
        Assert.True(downloaded.Headers.CacheControl?.NoStore);
        Assert.Equal(expectedFile, await downloaded.Content.ReadAsByteArrayAsync());
        using var deniedDownload = await other.GetAsync(path + "/download");
        Assert.Equal(HttpStatusCode.NotFound, deniedDownload.StatusCode);
    }

    [Fact]
    public async Task Saved_conversations_survive_restart_and_only_the_owner_can_read_append_or_delete_them()
    {
        await using var original = new EditorialFactory();
        var userId = Guid.NewGuid();
        var token = TestTokens.Student(userId);
        EditorialReview report;
        using (var first = Client(original, token))
        {
            using var form = new MultipartFormDataContent
            {
                { new StringContent(WordingQuote), "text" },
                { new StringContent("true"), "saveConversation" }
            };
            using var reviewed = await first.PostAsync(Prefix + "/review", form);
            report = await ReadAsync<EditorialReview>(reviewed);
        }

        using var restarted = original.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.AddHttpClient<EditorialOllama>().ConfigurePrimaryHttpMessageHandler(() => new ModelHandler(new ModelReview([])))));
        using var owner = Client(restarted, TestTokens.Student(userId));
        using var other = Client(restarted, TestTokens.Teacher());
        var info = Assert.IsType<ConversationInfo>(report.Conversation);
        var path = Prefix + $"/conversations/{info.Id}";

        using var extracted = await owner.GetAsync($"{path}/documents/{report.Document!.Id}/download");
        Assert.Equal(HttpStatusCode.NotFound, extracted.StatusCode);

        using var listed = await owner.GetAsync(Prefix + "/conversations");
        Assert.Equal(info, Assert.Single(await ReadAsync<ConversationInfo[]>(listed)));
        Assert.True(listed.Headers.CacheControl?.NoStore);
        using var otherList = await other.GetAsync(Prefix + "/conversations");
        Assert.Empty(await ReadAsync<ConversationInfo[]>(otherList));
        using var denied = await other.GetAsync(path);
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        using var ignored = await other.DeleteAsync(path);
        Assert.Equal(HttpStatusCode.NoContent, ignored.StatusCode);

        var request = new EditorialChatRequest("Cần sửa câu nào?", [], report.Document!.Id, true, info.Id);
        using var rejected = await other.PostAsJsonAsync(Prefix + "/chat", request);
        Assert.Equal(HttpStatusCode.NotFound, rejected.StatusCode);
        using var replied = await owner.PostAsJsonAsync(Prefix + "/chat", request);
        var answer = await ReadAsync<EditorialChatResponse>(replied);
        Assert.Equal(info.Id, answer.Conversation!.Id);
        Assert.Equal(WordingQuote, Assert.Single(answer.DraftExcerpts).Text);

        using var loaded = await owner.GetAsync(path);
        var conversation = await ReadAsync<EditorialConversation>(loaded);
        Assert.Collection(conversation.Exchanges,
            turn => Assert.Equal(report.Document, turn.Review!.Document),
            turn => Assert.Equal(answer.Answer, turn.Chat!.Answer));

        using var newChat = await owner.PostAsJsonAsync(Prefix + "/chat", new EditorialChatRequest("Cuộc trò chuyện khác", [], SaveConversation: true));
        var second = await ReadAsync<EditorialChatResponse>(newChat);
        Assert.NotEqual(info.Id, second.Conversation!.Id);
        using var deleted = await owner.DeleteAsync(path);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        using var missing = await owner.GetAsync(path);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        using var gone = await owner.PostAsJsonAsync(Prefix + "/chat", request);
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        using var remaining = await owner.GetAsync(Prefix + "/conversations");
        Assert.Equal(second.Conversation, Assert.Single(await ReadAsync<ConversationInfo[]>(remaining)));
    }

    [Fact]
    public async Task Legacy_review_can_restore_its_matching_original_without_replacing_the_report()
    {
        await using var factory = new EditorialFactory();
        var userId = Guid.NewGuid();
        using var owner = Client(factory, TestTokens.Student(userId));
        using var other = Client(factory, TestTokens.Teacher());
        var document = new DraftDocument(Guid.NewGuid(), "ban-cu.docx");
        var report = new EditorialReview(document.FileName, 0, [], Document: document);
        var storage = factory.Services.GetRequiredService<EditorialConversations>();
        var saved = await storage.AppendAsync(userId, null, new ConversationExchange(document.FileName, null, report),
            new StoredDraft(document, WordingQuote), CancellationToken.None);
        var conversationPath = $"{Prefix}/conversations/{saved.Id}";
        var path = $"{conversationPath}/documents/{document.Id}";
        using var unavailable = await owner.GetAsync(path + "/download");
        Assert.Equal(HttpStatusCode.NotFound, unavailable.StatusCode);
        using var wrong = new MultipartFormDataContent { { Docx("Nội dung khác"), "file", document.FileName } };
        using var rejected = await owner.PutAsync(path + "/original", wrong);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        using var denied = new MultipartFormDataContent { { Docx(WordingQuote), "file", document.FileName } };
        using var forbidden = await other.PutAsync(path + "/original", denied);
        Assert.Equal(HttpStatusCode.NotFound, forbidden.StatusCode);

        using var binary = Docx(WordingQuote);
        var expected = await binary.ReadAsByteArrayAsync();
        using var upload = new MultipartFormDataContent { { binary, "file", document.FileName } };
        using var restored = await owner.PutAsync(path + "/original", upload);
        Assert.True((await ReadAsync<DraftDocument>(restored)).HasOriginal);
        using var downloads = await owner.GetAsync(path + "/download");
        Assert.Equal(document.FileName, downloads.Content.Headers.ContentDisposition!.FileNameStar);
        Assert.Equal(expected, await downloads.Content.ReadAsByteArrayAsync());
        using var loaded = await owner.GetAsync(conversationPath);
        var savedReview = Assert.Single((await ReadAsync<EditorialConversation>(loaded)).Exchanges).Review!;
        Assert.True(savedReview.Document!.HasOriginal);
        Assert.Equal(report.FileName, savedReview.FileName);
    }

    [Fact]
    public async Task Review_upload_keeps_the_original_file_in_the_saved_conversation()
    {
        await using var factory = new EditorialFactory();
        using var owner = Client(factory, TestTokens.Student());
        using var file = Docx(WordingQuote);
        var expected = await file.ReadAsByteArrayAsync();
        using var form = new MultipartFormDataContent { { file, "file", "tham-dinh.docx" }, { new StringContent("true"), "saveConversation" } };
        using var response = await owner.PostAsync(Prefix + "/review", form);
        var report = await ReadAsync<EditorialReview>(response);
        Assert.True(report.Document!.HasOriginal);
        var conversation = $"{Prefix}/conversations/{report.Conversation!.Id}";
        var filePath = $"{conversation}/documents/{report.Document.Id}/download";
        using var result = await owner.GetAsync(filePath);
        Assert.Equal("tham-dinh.docx", result.Content.Headers.ContentDisposition!.FileNameStar);
        Assert.Equal(expected, await result.Content.ReadAsByteArrayAsync());
        using var removed = await owner.DeleteAsync(conversation);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        using var unavailable = await owner.GetAsync(filePath);
        Assert.Equal(HttpStatusCode.NotFound, unavailable.StatusCode);
    }

    [Fact]
    public async Task Single_article_keeps_the_whole_file_even_when_the_model_starts_at_the_title()
    {
        var model = SampleArticle(3);
        var text = $"Thông tin đầu tệp.\nTác giả A.\nBài viết\n{WordingQuote}\n" +
            "Bài viết đề xuất công bố kết quả kiểm tra để người đọc có thể đối chiếu căn cứ, xác minh diễn biến và đánh giá lập luận.";
        var report = await SubmitReviewAsync(new ModelReview([model]), text);

        var article = Assert.Single(report.Articles);
        Assert.Equal(1, article.StartLine);
        Assert.Equal(5, article.EndLine);
        Assert.Equal(model.Summary, article.Summary);
        Assert.False(report.ReviewedAsWhole);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Unusable_boundaries_trigger_an_analysis_of_the_entire_document(bool empty)
    {
        var model = SampleArticle(0);
        var initial = new ModelReview(empty ? [] : [model with { Summary = "Báo cáo tách sai." }, SampleArticle(999)]);
        var text = $"Lời dẫn.\n{WordingQuote}\n" +
            "Bài viết đề xuất công bố kết quả kiểm tra để người đọc có thể đối chiếu căn cứ, xác minh diễn biến và đánh giá lập luận.";
        var report = await SubmitReviewAsync(initial, text, model);

        var article = Assert.Single(report.Articles);
        Assert.True(report.ReviewedAsWhole);
        Assert.Equal(1, article.StartLine);
        Assert.Equal(3, article.EndLine);
        Assert.Equal(model.Summary, article.Summary);
        Assert.Equal(WordingQuote, Assert.Single(article.Wording).Quote);
    }

    [Fact]
    public async Task Library_persists_and_review_keeps_evidence_scoped_to_each_article()
    {
        var response = new ModelReview(
        [
            new ModelArticle("Bài A", 2, "editorial", "Có luận điểm.", "Kiểm tra", "Tóm tắt A", ["Luận điểm A"], "Thông điệp A",
                [new Position("asserts", WordingQuote, "Tác giả nêu yêu cầu.")],
                [new Wording(WordingQuote, "Không", "Bỏ từ này sẽ đảo nghĩa.")],
                [
                    new ModelComparison("review", WordingQuote, "Tác giả khẳng định.", "Cần đối chiếu.", 1, Citation),
                    new ModelComparison("review", WordingQuote, "Tác giả khẳng định.", "Nguồn sai.", 1, "Dẫn chứng không tồn tại"),
                    new ModelComparison("review", "Câu bịa đặt.", "", "Câu sai.", 1, Citation)
                ],
                new CombatReview("Yêu cầu chứng cứ", "Phản bác trực tiếp", "Lý lẽ rõ", [new EvidenceNote(WordingQuote, "Đoạn tốt.")], []),
                [new AttributedQuote(Citation, "Theo Văn kiện kiểm tra mẫu")]),
            new ModelArticle("Bài B", 5, "other", "Bài nghiên cứu kỹ thuật.", "Thử nghiệm", "Tóm tắt B", [], "Thông điệp B",
                [], [], [], new CombatReview("Bài chuyên ngành.", "", "", [], []), [])
        ]);
        await using var original = new EditorialFactory();
        using var teacher = Client(original, TestTokens.Teacher());
        using var upload = Upload(Citation + "\n" + Uncredited);
        using var uploaded = await teacher.PostAsync(Prefix + "/sources", upload);
        var source = await ReadAsync<SourceInfo>(uploaded);
        using var settings = await teacher.PutAsJsonAsync(Prefix + "/sources/thresholds", new ReviewThresholds(5, 5));
        await ReadAsync<ReviewThresholds>(settings);

        using var restarted = original.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.AddHttpClient<EditorialOllama>().ConfigurePrimaryHttpMessageHandler(() => new ModelHandler(response))));
        using var restartedTeacher = Client(restarted, TestTokens.Teacher());
        using var listed = await restartedTeacher.GetAsync(Prefix + "/sources");
        var library = await ReadAsync<SourceLibrary>(listed);
        Assert.Equal(source.Id, Assert.Single(library.Sources).Id);
        Assert.Equal(5, library.Thresholds.CitedPercent);
        using var downloaded = await restartedTeacher.GetAsync(Prefix + $"/sources/{source.Id}/download");
        Assert.Equal(HttpStatusCode.OK, downloaded.StatusCode);
        Assert.EndsWith("nguon.docx", downloaded.Content.Headers.ContentDisposition!.FileNameStar);

        var articleText = $"""
            Bài A.
            Theo Văn kiện kiểm tra mẫu, “{Citation}”.
            {WordingQuote}
            {Uncredited}.
            Bài B.
            Thiết kế mạch dùng một bộ dao động ổn định trong từng phép đo ở phòng thí nghiệm.
            Các số liệu được thu thập từ thiết bị và xử lý bằng phương pháp hồi quy tuyến tính.
            """;
        using var submission = new MultipartFormDataContent { { Docx(articleText), "file", "hai-bai.docx" } };
        using var student = Client(restarted, TestTokens.Student());
        using var reviewed = await student.PostAsync(Prefix + "/review", submission);
        var report = await ReadAsync<EditorialReview>(reviewed);
        Assert.Equal("hai-bai.docx", report.FileName);
        Assert.Equal(2, report.Articles.Length);
        Assert.False(report.ReviewedAsWhole);
        Assert.Equal(1, report.Articles[0].StartLine);
        Assert.Equal(4, report.Articles[0].EndLine);
        Assert.Equal("other", report.Articles[1].Genre);
        var first = report.Articles[0];
        Assert.Equal("Không", Assert.Single(first.Wording).Term);
        var comparison = Assert.Single(first.Comparisons);
        Assert.Equal(Citation, comparison.Basis.Text);
        Assert.Contains(WordingQuote, comparison.Context);
        Assert.True(first.Overlap.CitedWarning);
        Assert.True(first.Overlap.UncreditedWarning);
        Assert.Contains(first.Overlap.Matches, item => item.Citation is not null && item.Quote == Citation);
        Assert.Contains(first.Overlap.Matches, item => item.Citation is null && item.Quote == Uncredited);
        Assert.Equal(0m, report.Articles[1].Overlap.UncreditedPercent);

        var draft = Assert.IsType<DraftDocument>(report.Document);
        using var asked = await student.PostAsJsonAsync(Prefix + "/chat", new EditorialChatRequest("Tìm căn cứ về minh bạch trong bài này.", [], draft.Id));
        var answer = await ReadAsync<EditorialChatResponse>(asked);
        Assert.Contains("[1]", answer.Answer);
        Assert.Equal(source.Id, Assert.Single(answer.Sources).Source.Id);
        Assert.Equal(draft, answer.Document);
        Assert.Equal(new DraftExcerpt(WordingQuote, 3, 3), Assert.Single(answer.DraftExcerpts));
    }

    private static ModelArticle SampleArticle(int start) => new("Bài viết", start, "editorial", "Có luận điểm.", "Kiểm tra",
        "Bài viết giải thích vai trò của chứng cứ.", [], "", [],
        [new Wording(WordingQuote, "Không", "Bỏ từ này sẽ đảo nghĩa.")], [],
        new CombatReview("Kiểm chứng lập luận.", "", "", [], []), []);

    private static async Task<EditorialReview> SubmitReviewAsync(ModelReview initial, string text, ModelArticle? whole = null)
    {
        await using var original = new EditorialFactory();
        using var factory = original.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.AddHttpClient<EditorialOllama>().ConfigurePrimaryHttpMessageHandler(() => new ModelHandler(initial, whole))));
        using var student = Client(factory, TestTokens.Student());
        using var form = new MultipartFormDataContent { { new StringContent(text), "text" } };
        using var response = await student.PostAsync(Prefix + "/review", form);
        return await ReadAsync<EditorialReview>(response);
    }

    private static HttpClient Client(WebApplicationFactory<Program> factory, string token)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static MultipartFormDataContent Upload(string text) => new()
    {
        { Docx(text), "file", "nguon.docx" },
        { new StringContent("Văn kiện kiểm tra mẫu"), "title" },
        { new StringContent("official"), "kind" }
    };

    private static ByteArrayContent Docx(string value)
    {
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry("word/document.xml");
            entry.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
            using var writer = new StreamWriter(entry.Open());
            writer.Write("<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>");
            foreach (var line in value.Split('\n'))
                writer.Write($"<w:p><w:r><w:t>{System.Security.SecurityElement.Escape(line)}</w:t></w:r></w:p>");
            writer.Write("</w:body></w:document>");
        }
        return new ByteArrayContent(memory.ToArray());
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var envelope = await response.Content.ReadFromJsonAsync<ApiResponse<T>>();
        return Assert.IsType<T>(envelope!.Data);
    }

    private sealed class EditorialFactory : WebApplicationFactory<Program>
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("editorial-tests-");

        protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Editorial:StoragePath"] = Path.Combine(_root.FullName, ".editorial"),
                ["Editorial:Ollama:BaseUrl"] = "http://127.0.0.1:11434"
            }));

        public override async ValueTask DisposeAsync()
        {
            await base.DisposeAsync();
            if (_root.Exists)
                _root.Delete(recursive: true);
        }
    }

    private sealed class FailedModelHandler(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(status)
            {
                Content = JsonContent.Create(new { done = true, done_reason = "length", message = new { content = "{}" } })
            });
    }

    private sealed class ModelHandler(ModelReview review, ModelArticle? whole = null) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("http://127.0.0.1:11434/api/chat", request.RequestUri!.AbsoluteUri);
            Assert.Null(request.Headers.Authorization);
            var wireJson = await request.Content!.ReadAsStringAsync(ct);
            using var body = JsonDocument.Parse(wireJson);
            var root = body.RootElement;
            Assert.Equal("gemma4:26b-a4b-it-q4_K_M", root.GetProperty("model").GetString());
            Assert.False(root.GetProperty("stream").GetBoolean());
            Assert.False(root.GetProperty("think").GetBoolean());
            Assert.False(root.GetProperty("truncate").GetBoolean());
            Assert.False(root.GetProperty("shift").GetBoolean());
            Assert.Equal(65_536, root.GetProperty("options").GetProperty("num_ctx").GetInt32());
            var messages = root.GetProperty("messages");
            Assert.Equal("system", messages[0].GetProperty("role").GetString());
            Assert.Equal("user", messages[1].GetProperty("role").GetString());
            using var input = JsonDocument.Parse(messages[1].GetProperty("content").GetString()!);
            var schema = root.GetProperty("format").GetProperty("properties");
            var reviewing = input.RootElement.TryGetProperty("officialSources", out var sources);
            var hasDraft = input.RootElement.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.Object;
            var wholeDocument = schema.TryGetProperty("genre", out _);
            if (reviewing)
            {
                Assert.True(schema.TryGetProperty("articles", out _) || wholeDocument);
                if (wholeDocument)
                {
                    Assert.NotNull(whole);
                    Assert.False(schema.TryGetProperty("startLine", out _));
                    Assert.Contains("1: Lời dẫn.", input.RootElement.GetProperty("document").GetString());
                }
                if (sources.GetArrayLength() > 0)
                {
                    Assert.Contains(Citation, wireJson);
                    Assert.Contains(Citation, sources[0].GetProperty("text").GetString());
                }
            }
            else
            {
                Assert.True(schema.TryGetProperty("answer", out _));
                if (hasDraft)
                    Assert.Contains(WordingQuote, draft.GetProperty("document").GetString());
            }

            var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
            object reply = wholeDocument ? whole! :
                reviewing ? review : new ModelAnswer("Nội dung theo kho nguồn [1].", [1, 999],
                    hasDraft ? [WordingQuote, "Câu trích không có trong bản thảo."] : []);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    done = true,
                    done_reason = "stop",
                    message = new { role = "assistant", content = JsonSerializer.Serialize(reply, options) }
                })
            };
        }
    }
}
