using System.Security.Claims;
using AiService.Api.AiProviders;
using Shared.Contracts;
using Shared.Infrastructure.Auth;
using Shared.Infrastructure.Common;

namespace AiService.Api.Editorial;

internal static class EditorialEndpoints
{
    public static IEndpointRouteBuilder MapEditorialEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/ai/editorial").WithTags("Trợ lý Chính luận")
            .RequireAuthorization(policy => policy.RequireRole(Roles.Student, Roles.Teacher));

        var history = group.MapGroup("/conversations").AddEndpointFilter((context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            return next(context);
        });
        history.MapGet("", (ClaimsPrincipal principal, EditorialConversations conversations, CancellationToken ct) =>
            Execute(() => conversations.ListAsync(principal.GetUserId(), ct)));
        history.MapGet("/{id:guid}", (Guid id, ClaimsPrincipal principal, EditorialConversations conversations, CancellationToken ct) =>
            Execute(async () => (await conversations.GetAsync(principal.GetUserId(), id, ct)).Conversation));
        history.MapGet("/{id:guid}/documents/{documentId:guid}", (Guid id, Guid documentId, ClaimsPrincipal principal,
            EditorialConversations conversations, CancellationToken ct) => Execute(async () =>
            {
                var draft = await conversations.GetDocumentAsync(principal.GetUserId(), id, documentId, ct);
                return new SourceDocument(draft.Document.FileName, draft.Text);
            }));
        history.MapGet("/{id:guid}/documents/{documentId:guid}/download", async (Guid id, Guid documentId,
            ClaimsPrincipal principal, EditorialConversations conversations, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            var draft = await conversations.GetDocumentAsync(userId, id, documentId, ct);
            if (!draft.Document.HasOriginal) throw new NotFoundException("Báo cáo này chưa có tệp gốc để tải.");
            return Results.File(await conversations.ReadOriginalAsync(userId, id, documentId, ct),
                "application/octet-stream", draft.Document.FileName);
        });
        history.MapPut("/{id:guid}/documents/{documentId:guid}/original", (Guid id, Guid documentId, HttpRequest request,
            ClaimsPrincipal principal, DocumentTextReader reader, EditorialConversations conversations, CancellationToken ct) =>
            Execute(async () =>
            {
                var userId = principal.GetUserId();
                var draft = await conversations.GetDocumentAsync(userId, id, documentId, ct);
                if (draft.Document.HasOriginal) return draft.Document;
                var form = await ReadFormAsync(request, ct);
                var file = form.Files.GetFile("file") ?? throw new EditorialInputException("Hãy chọn tệp gốc.");
                var originalExtension = Path.GetExtension(draft.Document.FileName);
                if (originalExtension.Length == 0 || !originalExtension.Equals(Path.GetExtension(DocumentTextReader.FileName(file)), StringComparison.OrdinalIgnoreCase))
                    throw new EditorialInputException("Hãy chọn tệp cùng định dạng với tài liệu đã gửi.");
                var text = await reader.ReadAsync(file, DocumentTextReader.ReviewLimit, ct);
                if (EditorialText.Flat(text) != EditorialText.Flat(draft.Text))
                    throw new EditorialInputException("Nội dung tệp không khớp với tài liệu đã thẩm định.");
                return await conversations.RestoreOriginalAsync(userId, id, documentId, await ReadOriginalAsync(file, ct), ct);
            }));
        history.MapDelete("/{id:guid}", async (Guid id, ClaimsPrincipal principal, EditorialConversations conversations, CancellationToken ct) =>
        {
            await conversations.DeleteAsync(principal.GetUserId(), id, ct);
            return Results.NoContent();
        });

        group.MapPost("/chat", (EditorialChatRequest request, ClaimsPrincipal principal, EditorialService service,
            DraftDocuments drafts, EditorialConversations conversations, CancellationToken ct) =>
            Execute(async () =>
            {
                var userId = principal.GetUserId();
                var saved = request.ConversationId is Guid conversationId
                    ? await conversations.GetAsync(userId, conversationId, ct)
                    : null;
                var draft = request.DocumentId is Guid documentId
                    ? saved?.Drafts.GetValueOrDefault(documentId) ?? await drafts.GetAsync(userId, documentId, ct)
                    : null;
                var answer = await service.ChatAsync(request, draft, ct);
                if (!request.SaveConversation && saved is null) return answer;

                var exchange = new ConversationExchange(request.Message.Trim(), answer, null);
                var info = await conversations.AppendAsync(userId, request.ConversationId, exchange, draft, ct);
                return answer with { Conversation = info };
            }));

        group.MapPost("/documents", (HttpRequest request, ClaimsPrincipal principal, DocumentTextReader reader,
            DraftDocuments drafts, CancellationToken ct) =>
            Execute(async () =>
            {
                var form = await ReadFormAsync(request, ct);
                var file = form.Files.GetFile("file") ?? throw new EditorialInputException("Hãy chọn tệp bài viết để hỏi đáp.");
                var name = DocumentTextReader.FileName(file);
                var text = await reader.ReadAsync(file, DocumentTextReader.ReviewLimit, ct);
                return await drafts.StoreAsync(principal.GetUserId(), name, text, ct, await ReadOriginalAsync(file, ct));
            }));

        group.MapPost("/review", (HttpRequest request, ClaimsPrincipal principal, DocumentTextReader reader,
            EditorialService service, DraftDocuments drafts, EditorialConversations conversations, CancellationToken ct) =>
            Execute(async () =>
            {
                var form = await ReadFormAsync(request, ct);
                var file = form.Files.GetFile("file");
                var pasted = form["text"].ToString();
                if (file is not null && !string.IsNullOrWhiteSpace(pasted))
                    throw new EditorialInputException("Hãy gửi một tệp hoặc một đoạn văn trong mỗi lượt thẩm định.");
                var name = file is null ? "Văn bản nhập" : DocumentTextReader.FileName(file);
                var text = file is null
                    ? DocumentTextReader.Validate(pasted, DocumentTextReader.ReviewLimit)
                    : await reader.ReadAsync(file, DocumentTextReader.ReviewLimit, ct);
                var userId = principal.GetUserId();
                var conversationId = ReadConversationId(form);
                if (conversationId is Guid id) await conversations.GetAsync(userId, id, ct);
                var report = await service.ReviewAsync(text, name, ct);
                var original = file is null ? null : await ReadOriginalAsync(file, ct);
                if (conversationId is null && form["saveConversation"] != "true")
                    return report with { Document = await drafts.StoreAsync(userId, name, text, ct, original) };

                var document = new DraftDocument(Guid.NewGuid(), name, original is not null);
                report = report with { Document = document };
                var exchange = new ConversationExchange(file is null ? text : name, null, report);
                var info = await conversations.AppendAsync(userId, conversationId, exchange, new StoredDraft(document, text, original), ct);
                return report with { Conversation = info };
            }));

        var sources = group.MapGroup("/sources");
        sources.MapGet("", (EditorialLibrary library) =>
            Results.Ok(ApiResponse<SourceLibrary>.Ok(library.GetLibrary())));
        sources.MapGet("/{id:guid}", async (Guid id, HttpContext context, EditorialLibrary library, CancellationToken ct) =>
        {
            var document = await library.ReadSourceAsync(id, ct);
            context.Response.Headers.CacheControl = "private, no-store";
            return Results.Ok(ApiResponse<SourceDocument>.Ok(document));
        });

        var managedSources = sources.MapGroup("").RequireAuthorization(policy => policy.RequireRole(Roles.Teacher));
        managedSources.MapPost("", (HttpRequest request, DocumentTextReader reader, EditorialLibrary library, CancellationToken ct) =>
            Execute(async () =>
            {
                var form = await ReadFormAsync(request, ct);
                var file = form.Files.GetFile("file") ?? throw new EditorialInputException("Hãy chọn tệp nguồn.");
                return await library.AddAsync(file, form["title"].ToString(), form["kind"].ToString(),
                    form["url"].ToString(), reader, ct);
            }));

        managedSources.MapPost("/uploads", (HttpRequest request, ClaimsPrincipal principal, SourceUploadJobs jobs, CancellationToken ct) =>
            Execute(async () =>
            {
                var form = await ReadFormAsync(request, ct);
                var file = form.Files.GetFile("file") ?? throw new EditorialInputException("Hãy chọn tệp nguồn.");
                return await jobs.EnqueueAsync(principal.GetUserId(), file, form["title"].ToString(),
                    form["kind"].ToString(), form["url"].ToString(), ct);
            }));
        managedSources.MapGet("/uploads/{id:guid}", (Guid id, HttpContext context, ClaimsPrincipal principal, SourceUploadJobs jobs) =>
        {
            var status = jobs.Get(principal.GetUserId(), id);
            context.Response.Headers.CacheControl = "private, no-store";
            return Results.Ok(ApiResponse<SourceUploadStatus>.Ok(status));
        });

        managedSources.MapPut("/{id:guid}/title", (Guid id, SourceTitleUpdate update, EditorialLibrary library, CancellationToken ct) =>
            Execute(() => library.RenameAsync(id, update.Title, ct)));

        managedSources.MapDelete("/{id:guid}", async (Guid id, EditorialLibrary library, CancellationToken ct) =>
        {
            await library.DeleteAsync(id, ct);
            return Results.NoContent();
        });

        managedSources.MapGet("/{id:guid}/download", (Guid id, EditorialLibrary library) =>
        {
            var (info, content) = library.GetOriginal(id);
            return Results.File(content, "application/octet-stream", info.FileName);
        });

        managedSources.MapPut("/thresholds", (ReviewThresholds thresholds, EditorialLibrary library, CancellationToken ct) =>
            Execute(() => library.SaveThresholdsAsync(thresholds, ct)));

        return app;
    }

    private static async Task<byte[]> ReadOriginalAsync(IFormFile file, CancellationToken ct)
    {
        using var buffer = new MemoryStream((int)file.Length);
        await file.CopyToAsync(buffer, ct);
        return buffer.ToArray();
    }

    private static Guid? ReadConversationId(IFormCollection form)
    {
        var value = form["conversationId"].ToString();
        if (value.Length == 0) return null;
        return Guid.TryParse(value, out var id) ? id :
            throw new EditorialInputException("Mã cuộc trò chuyện không hợp lệ.");
    }

    private static async Task<IFormCollection> ReadFormAsync(HttpRequest request, CancellationToken ct)
    {
        const long maxRequest = DocumentTextReader.FileLimit + 256_000;
        if (!request.HasFormContentType)
            throw new EditorialInputException("Yêu cầu cần có dữ liệu biểu mẫu.");
        if (request.ContentLength > maxRequest)
            throw new EditorialInputException("Tệp vượt quá dung lượng tối đa 10 MB.");
        try
        {
            var form = await request.ReadFormAsync(new Microsoft.AspNetCore.Http.Features.FormOptions
            {
                MultipartBodyLengthLimit = DocumentTextReader.FileLimit,
                ValueCountLimit = 8,
                ValueLengthLimit = DocumentTextReader.ReviewLimit * 4
            }, ct);
            if (form.Files.Count > 1)
                throw new EditorialInputException("Mỗi lượt chỉ nhận một tệp.");
            return form;
        }
        catch (InvalidDataException)
        {
            throw new EditorialInputException("Dữ liệu tải lên không hợp lệ hoặc vượt quá giới hạn.");
        }
    }

    private static async Task<IResult> Execute<T>(Func<Task<T>> action)
    {
        try
        {
            return Results.Ok(ApiResponse<T>.Ok(await action()));
        }
        catch (EditorialInputException ex)
        {
            return Results.BadRequest(ApiResponse<T>.Fail(ErrorCodes.ValidationError, ex.Message));
        }
        catch (AiProviderTransientException ex)
        {
            return Results.Json(ApiResponse<T>.Fail(ErrorCodes.RateLimited, ex.Message, ex.RetryAfterSeconds),
                statusCode: StatusCodes.Status429TooManyRequests);
        }
        catch (AiProviderPermanentException ex)
        {
            return Results.Json(ApiResponse<T>.Fail(ErrorCodes.AiUnavailable, ex.Message),
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }
}
