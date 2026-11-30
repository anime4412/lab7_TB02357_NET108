using System.Globalization;
using System.Text;
using LibraryHub.Domain;

namespace LibraryHub.Web;

public sealed record IndexedBookSearchEntry(
    int Id,
    string Title,
    string AuthorName,
    string CategoryName,
    int CategoryId,
    int PublicationYear,
    int PageCount,
    string Isbn,
    int AvailableQuantity,
    BookStatus Status,
    long ViewCount,
    DateTimeOffset CreatedAt,
    string Description,
    string CoverImagePath,
    string NormTitle,
    string NormAuthor,
    string NormCategory,
    string NormKeywords,
    string NormIsbn,
    string NormDescription,
    string[] TitleWords,
    string[] MetaWords);

public sealed record IndexedCategorySearchEntry(
    int Id,
    string Name,
    string? Description,
    string? ImagePath,
    int BookCount,
    string NormName,
    string NormDescription,
    string[] NameWords);

public static class SmartSearchHelper
{
    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var decomposed = value.Trim().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        var lastWasSpace = true;

        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
                continue;
            var mapped = ch switch
            {
                'đ' or 'Đ' => 'd',
                _ => char.ToLowerInvariant(ch)
            };
            if (char.IsLetterOrDigit(mapped))
            {
                sb.Append(mapped);
                lastWasSpace = false;
            }
            else if (!lastWasSpace)
            {
                sb.Append(' ');
                lastWasSpace = true;
            }
        }
        if (sb.Length > 0 && sb[^1] == ' ') sb.Length--;
        return sb.ToString();
    }

    public static string[] Tokenize(string? value)
    {
        var norm = Normalize(value);
        if (norm.Length == 0) return [];
        return norm.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    public static (string NormQuery, string[] Tokens) PrepareQuery(string? rawQuery)
    {
        var norm = Normalize(rawQuery);
        if (norm.Length == 0) return ("", []);
        return (norm, norm.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    public static IndexedBookSearchEntry BuildBookEntry(
        int id,
        string title,
        string authorName,
        string categoryName,
        int categoryId,
        int publicationYear,
        int pageCount,
        string isbn,
        string? keywords,
        string? description,
        int availableQuantity,
        BookStatus status,
        long viewCount,
        DateTimeOffset createdAt,
        string? coverImagePath)
    {
        var normTitle = Normalize(title);
        var normAuthor = Normalize(authorName);
        var normCategory = Normalize(categoryName);
        var normKeywords = Normalize(keywords);
        var normIsbn = Normalize(isbn);
        var normDescription = Normalize(description);
        var titleWords = normTitle.Length == 0 ? [] : normTitle.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var metaWords = BuildMetaWords(normAuthor, normCategory, normKeywords);

        return new IndexedBookSearchEntry(
            id,
            title,
            authorName,
            categoryName,
            categoryId,
            publicationYear,
            pageCount > 0 ? pageCount : 200,
            isbn,
            availableQuantity,
            status,
            viewCount,
            createdAt,
            description ?? "",
            coverImagePath ?? "",
            normTitle,
            normAuthor,
            normCategory,
            normKeywords,
            normIsbn,
            normDescription,
            titleWords,
            metaWords);
    }

    public static IndexedCategorySearchEntry BuildCategoryEntry(
        int id,
        string name,
        string? description,
        string? imagePath,
        int bookCount)
    {
        var normName = Normalize(name);
        var normDesc = Normalize(description);
        var words = normName.Length == 0 ? [] : normName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return new IndexedCategorySearchEntry(id, name, description, imagePath, bookCount, normName, normDesc, words);
    }

    public static int ScoreIndexedBook(IndexedBookSearchEntry entry, string normQuery, string[] queryTokens)
    {
        if (normQuery.Length == 0) return 0;

        var score = 0;
        var title = entry.NormTitle;
        var author = entry.NormAuthor;
        var category = entry.NormCategory;
        var keywords = entry.NormKeywords;
        var isbn = entry.NormIsbn;
        var description = entry.NormDescription;

        if (title == normQuery || isbn == normQuery) score += 200;
        else if (title.StartsWith(normQuery, StringComparison.Ordinal)) score += 130;
        else if (title.Contains(normQuery, StringComparison.Ordinal)) score += 95;

        if (author.Length > 0 && author.Contains(normQuery, StringComparison.Ordinal)) score += 70;
        if (category.Length > 0 && category.Contains(normQuery, StringComparison.Ordinal)) score += 65;
        if (keywords.Length > 0 && keywords.Contains(normQuery, StringComparison.Ordinal)) score += 50;
        if (isbn.Length > 0 && isbn.Contains(normQuery, StringComparison.Ordinal)) score += 90;
        if (description.Length > 0 && description.Contains(normQuery, StringComparison.Ordinal)) score += 25;

        if (queryTokens.Length > 0)
        {
            var matchedTokens = 0;
            foreach (var token in queryTokens)
            {
                var tokenScore = 0;
                if (title.Contains(token, StringComparison.Ordinal))
                    tokenScore += 36;
                else if (HasFuzzyWordMatch(token, entry.TitleWords))
                    tokenScore += 22;

                if (author.Contains(token, StringComparison.Ordinal)
                    || category.Contains(token, StringComparison.Ordinal)
                    || keywords.Contains(token, StringComparison.Ordinal)
                    || isbn.Contains(token, StringComparison.Ordinal))
                    tokenScore += 24;
                else if (HasFuzzyWordMatch(token, entry.MetaWords))
                    tokenScore += 14;
                else if (description.Contains(token, StringComparison.Ordinal))
                    tokenScore += 10;

                if (tokenScore > 0)
                {
                    matchedTokens++;
                    score += tokenScore;
                }
            }

            if (matchedTokens == queryTokens.Length && queryTokens.Length > 1)
                score += 40;
        }

        if (score > 0 && entry.AvailableQuantity > 0) score += 4;
        return score;
    }

    public static int ScoreIndexedCategory(IndexedCategorySearchEntry entry, string normQuery, string[] queryTokens)
    {
        if (normQuery.Length == 0) return 0;

        var name = entry.NormName;
        var desc = entry.NormDescription;
        var score = 0;

        if (name == normQuery) score += 160;
        else if (name.StartsWith(normQuery, StringComparison.Ordinal)) score += 110;
        else if (name.Contains(normQuery, StringComparison.Ordinal)) score += 80;
        else if (desc.Contains(normQuery, StringComparison.Ordinal)) score += 30;
        else
        {
            foreach (var token in queryTokens)
            {
                if (name.Contains(token, StringComparison.Ordinal)) score += 35;
                else if (HasFuzzyWordMatch(token, entry.NameWords)) score += 20;
            }
        }
        return score;
    }

    public static int ScoreBook(Book book, string? rawQuery)
    {
        var (normQuery, queryTokens) = PrepareQuery(rawQuery);
        if (normQuery.Length == 0) return 0;

        var entry = BuildBookEntry(
            book.Id,
            book.Title,
            book.Author?.Name ?? "",
            book.Category?.Name ?? "",
            book.CategoryId,
            book.PublicationYear,
            book.PageCount,
            book.Isbn,
            book.Keywords,
            book.Description,
            book.AvailableQuantity,
            book.Status,
            book.ViewCount,
            book.CreatedAt,
            book.CoverImagePath);
        return ScoreIndexedBook(entry, normQuery, queryTokens);
    }

    public static int ScoreCategory(Category category, string? rawQuery)
    {
        var (normQuery, queryTokens) = PrepareQuery(rawQuery);
        if (normQuery.Length == 0) return 0;

        var entry = BuildCategoryEntry(category.Id, category.Name, category.Description, category.ImagePath, 0);
        return ScoreIndexedCategory(entry, normQuery, queryTokens);
    }

    private static string[] BuildMetaWords(string normAuthor, string normCategory, string normKeywords)
    {
        var list = new List<string>(12);
        if (normAuthor.Length > 0) list.AddRange(normAuthor.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (normCategory.Length > 0) list.AddRange(normCategory.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (normKeywords.Length > 0) list.AddRange(normKeywords.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return list.Count == 0 ? [] : [.. list];
    }

    private static bool HasFuzzyWordMatch(string token, string[] words)
    {
        if (token.Length < 4 || words.Length == 0) return false;
        var maxEdits = token.Length >= 7 ? 2 : 1;
        var prefixLen = Math.Min(3, token.Length);
        var tokenPrefix = token.AsSpan(0, prefixLen);

        foreach (var word in words)
        {
            if (Math.Abs(word.Length - token.Length) > maxEdits) continue;
            var dist = Levenshtein(token.AsSpan(), word.AsSpan());
            if (dist <= 1) return true;
            if (dist <= maxEdits
                && word.Length >= prefixLen
                && word.AsSpan(0, prefixLen).SequenceEqual(tokenPrefix))
                return true;
        }
        return false;
    }

    private static int Levenshtein(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
    {
        if (a.Length == 0) return b.Length;
        if (b.Length == 0) return a.Length;
        if (b.Length > 120) return Math.Abs(a.Length - b.Length) + 3;

        Span<int> prev = stackalloc int[b.Length + 1];
        Span<int> curr = stackalloc int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) prev[j] = j;

        for (var i = 1; i <= a.Length; i++)
        {
            curr[0] = i;
            var ai = a[i - 1];
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = ai == b[j - 1] ? 0 : 1;
                curr[j] = Math.Min(Math.Min(curr[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
            }
            curr.CopyTo(prev);
        }
        return prev[b.Length];
    }
}
