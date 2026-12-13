using System.Globalization;
using System.Text;
using EBank.Cbs.Domain;

namespace EBank.Cbs.Application;

public sealed record HistoryPage(IReadOnlyList<HistoryRow> Items, int Page, int Size, int Total);
public sealed record StatementFile(byte[] Content, string ContentType, string FileName);

/// <summary>CBS-03: balance, holds and transaction history with filters, statement export as CSV or PDF (W-CBS-04).</summary>
public sealed class StatementService(ICbsRepository repository, AccessService access)
{
    public const int MaxStatementRows = 10_000;

    /// <summary>GET /api/v1/accounts/{id}/transactions: a page of at most 50 rows, newest first.</summary>
    public async Task<HistoryPage> GetHistoryAsync(Guid userId, Guid customerId, Guid accountId, HistoryFilter filter,
        int page, int size, CancellationToken ct = default)
    {
        CustomerRules.EnsureCanUseBanking(await repository.GetCustomerReplicaAsync(customerId, ct));
        await access.GetAsync(userId, customerId, accountId, ct);
        Validate(filter);
        (page, size) = Paging.Normalize(page, size);
        var (rows, total) = await repository.GetHistoryAsync(accountId, filter, (page - 1) * size, size, ct);
        return new HistoryPage(rows, page, size, total);
    }

    /// <summary>GET /api/v1/accounts/{id}/statement: the filtered rows (up to 10,000) as CSV or PDF.</summary>
    public async Task<StatementFile> ExportAsync(Guid userId, Guid customerId, Guid accountId, HistoryFilter filter,
        string? format, CancellationToken ct = default)
    {
        CustomerRules.EnsureCanUseBanking(await repository.GetCustomerReplicaAsync(customerId, ct));
        var account = (await access.GetAsync(userId, customerId, accountId, ct)).Account;
        Validate(filter);
        var kind = (format ?? "csv").Trim().ToLowerInvariant();
        if (kind is not ("csv" or "pdf")) throw CbsErrors.Validation("format must be csv or pdf.");

        var (rows, _) = await repository.GetHistoryAsync(accountId, filter, 0, MaxStatementRows, ct);
        var name = $"statement-{account.Iban}-{filter.From:yyyyMMdd}-{filter.To:yyyyMMdd}".Replace("--", "-").TrimEnd('-');
        return kind == "csv"
            ? new StatementFile(Csv(rows), "text/csv; charset=utf-8", name + ".csv")
            : new StatementFile(Pdf(account, filter, rows), "application/pdf", name + ".pdf");
    }

    private static void Validate(HistoryFilter filter)
    {
        if (filter.From is not null && filter.To is not null && filter.To <= filter.From)
            throw CbsErrors.Validation("'to' must be after 'from'.");
        if (filter.MinAmount < 0 || filter.MaxAmount < 0 || filter.MinAmount > filter.MaxAmount)
            throw CbsErrors.Validation("minAmount and maxAmount must be positive and minAmount not above maxAmount.");
    }

    private static readonly string[] Header =
        ["date", "type", "status", "amount", "currency", "counterpartyName", "counterpartyIban", "fee", "purpose", "transactionId"];

    private static byte[] Csv(IReadOnlyList<HistoryRow> rows)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(',', Header));
        foreach (var r in rows)
        {
            sb.AppendLine(string.Join(',', new[]
            {
                r.CreatedAt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                r.Type.ToString(), r.Status.ToString(), Money(r.Amount), r.Currency, r.CounterpartyName ?? "",
                r.CounterpartyIban ?? "", r.Fee is null ? "" : Money(r.Fee.Value), r.Purpose ?? "", r.TransactionId.ToString()
            }.Select(CsvField)));
        }
        // UTF-8 with BOM so spreadsheet programs show Lithuanian letters correctly.
        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(sb.ToString())];
    }

    private static string CsvField(string value)
    {
        // Quote fields with separators, and neutralise formulas (=, +, -, @) in free text against CSV injection.
        var text = value.Length > 0 && "=+@".Contains(value[0]) ? "'" + value : value;
        return text.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? $"\"{text.Replace("\"", "\"\"")}\"" : text;
    }

    private static byte[] Pdf(Account account, HistoryFilter filter, IReadOnlyList<HistoryRow> rows)
    {
        var lines = new List<string>
        {
            "Account statement",
            $"IBAN: {account.Iban}   Currency: {account.Currency}",
            $"Period: {filter.From?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "start"} - " +
            $"{filter.To?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "today"}   Rows: {rows.Count}",
            "",
            $"{"Date",-17}{"Type",-15}{"Status",-11}{"Amount",14}  Counterparty"
        };
        lines.AddRange(rows.Select(r =>
            $"{r.CreatedAt.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),-17}" +
            $"{r.Type,-15}{r.Status,-11}{Money(r.Amount),14}  " +
            Truncate(r.CounterpartyName ?? r.CounterpartyIban ?? "", 40)));
        return SimplePdf.Render(lines);
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..(max - 1)] + "…";
    private static string Money(decimal value) => value.ToString("F2", CultureInfo.InvariantCulture);
}

/// <summary>
/// Minimal PDF 1.4 writer for text statements (monospaced Courier, A4, 60 lines per page). Written by hand because
/// AGENTS.md §4 allows no extra libraries.
/// </summary>
internal static class SimplePdf
{
    private const int LinesPerPage = 60;

    public static byte[] Render(IReadOnlyList<string> lines)
    {
        var pages = lines.Chunk(LinesPerPage).ToList();
        if (pages.Count == 0) pages.Add([]);

        // Objects: 1 catalog, 2 pages, 3 font, then per page: page object + content stream.
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "", // pages, filled below
            "<< /Type /Font /Subtype /Type1 /BaseFont /Courier /Encoding /WinAnsiEncoding >>"
        };
        var kids = new List<string>();
        foreach (var page in pages)
        {
            var pageObj = objects.Count + 1;
            var contentObj = pageObj + 1;
            kids.Add($"{pageObj} 0 R");
            var stream = new StringBuilder("BT /F1 9 Tf 11 TL 40 800 Td\n");
            foreach (var line in page) stream.Append('(').Append(Escape(line)).Append(") Tj T*\n");
            stream.Append("ET");
            var body = stream.ToString();
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 3 0 R >> >> /Contents {contentObj} 0 R >>");
            objects.Add($"<< /Length {Latin1.GetByteCount(body)} >>\nstream\n{body}\nendstream");
        }
        objects[1] = $"<< /Type /Pages /Kids [{string.Join(' ', kids)}] /Count {pages.Count} >>";

        using var ms = new MemoryStream();
        void Write(string s) { var b = Latin1.GetBytes(s); ms.Write(b, 0, b.Length); }
        Write("%PDF-1.4\n");
        var offsets = new List<long>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(ms.Position);
            Write($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xref = ms.Position;
        Write($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) Write($"{o:D10} 00000 n \n");
        Write($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return ms.ToArray();
    }

    // WinAnsi covers Latin-1; other letters (for example Lithuanian ą, č) are replaced by their base letter or '?'.
    private static readonly Encoding Latin1 = Encoding.Latin1;

    private static string Escape(string text)
    {
        var plain = new string(text.Normalize(NormalizationForm.FormD)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray())
            .Replace('…', '.');
        var sb = new StringBuilder();
        foreach (var c in plain)
        {
            if (c is '(' or ')' or '\\') sb.Append('\\').Append(c);
            else sb.Append(c <= 255 ? c : '?');
        }
        return sb.ToString();
    }
}
