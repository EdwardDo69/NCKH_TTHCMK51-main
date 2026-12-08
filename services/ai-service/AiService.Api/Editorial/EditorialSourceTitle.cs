namespace AiService.Api.Editorial;

internal static class EditorialSourceTitle
{
    private const int MaxLength = 180;
    private static readonly string[] TitleLabels = ["chủ đề", "tiêu đề", "tên tác phẩm", "tên bài viết"];
    private static readonly string[] OpeningHeadings =
    [
        "cộng hòa xã hội chủ nghĩa việt nam", "đảng cộng sản việt nam", "độc lập - tự do - hạnh phúc",
        "cuộc thi chính luận", "mục lục", "trang bìa",
    ];
    private static readonly string[] ContentPrefixes =
    [
        "tóm tắt:", "từ khóa:", "từ khoá:", "abstract:", "keywords:", "tác giả:", "thể loại:",
        "giới thiệu", "mở đầu", "phần thứ", "chương ", "đại tá", "trung tá", "thượng tá", "thiếu tá",
        "thiếu tướng", "trung tướng", "thượng tướng", "giáo sư", "tiến sĩ", "pgs", "gs,", "gs.", "ts,", "ts.",
    ];

    public static string FromContent(EditorialText body, string fileStem)
    {
        var opening = body.Lines.Where(line => line.Any(char.IsLetter)).Take(24).Select(EditorialText.Flat).ToArray();
        for (var i = 0; i < opening.Length; i++)
        {
            var separator = opening[i].IndexOf(':');
            if (separator < 0 || !TitleLabels.Contains(opening[i][..separator].TrimEnd(), StringComparer.OrdinalIgnoreCase))
                continue;
            var value = opening[i][(separator + 1)..].Trim();
            if (value.Length == 0 && i + 1 < opening.Length) return Limit(JoinHeading(opening, i + 1, opening[i + 1]));
            if (value.Length > 0) return Limit(JoinHeading(opening, i, value));
        }

        var start = Array.FindIndex(opening, line => !OpeningHeadings.Contains(line, StringComparer.OrdinalIgnoreCase) &&
            !line.StartsWith("(Nguồn:", StringComparison.OrdinalIgnoreCase) && !IsContent(line));
        if (start < 0) return Limit(opening.FirstOrDefault() ?? fileStem);
        return Limit(JoinHeading(opening, start, opening[start]));
    }

    private static string JoinHeading(string[] lines, int start, string title)
    {
        for (var i = start + 1; i < Math.Min(lines.Length, start + 4); i++)
        {
            var next = lines[i];
            if (IsContent(next) || title.Length + next.Length + 1 > MaxLength ||
                (!IsUppercase(title) && !StartsContinuation(next))) break;
            if (!IsUppercase(next) && !StartsContinuation(next)) break;
            title += " " + next;
        }
        return title;
    }

    private static bool IsContent(string line) => ContentPrefixes.Any(prefix => line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    private static bool StartsContinuation(string line) => char.IsLower(line[0]) ||
        line.StartsWith("Đại hội ", StringComparison.OrdinalIgnoreCase);

    private static bool IsUppercase(string line) => !line.Any(char.IsLower);

    private static string Limit(string value)
    {
        if (value.Length <= MaxLength) return value;
        var boundary = value.LastIndexOf(' ', MaxLength - 1);
        return value[..(boundary >= MaxLength / 2 ? boundary : MaxLength - 1)].TrimEnd() + "…";
    }
}
