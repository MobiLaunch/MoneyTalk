using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;

namespace MoneyTalk.App.Services;

public enum PersonalEntryType { Bill, Income, Expense, Debt, Savings }
public enum PersonalEntryStatus { Planned, Due, Paid, Received }

public sealed class PersonalFinanceEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public PersonalEntryType Type { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Category { get; set; } = "Other";
    public decimal Amount { get; set; }
    public DateTime Date { get; set; } = DateTime.Today;
    public DateTime? DueDate { get; set; }
    public PersonalEntryStatus Status { get; set; } = PersonalEntryStatus.Planned;
    public string Notes { get; set; } = string.Empty;
    public string ImportKey { get; set; } = string.Empty;
    public bool IsRecurring { get; set; }
    public string Recurrence { get; set; } = "Monthly";
}

public sealed class PersonalFinanceSnapshot
{
    public List<PersonalFinanceEntry> Entries { get; set; } = new();
}

public sealed class PersonalFinanceService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _filePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MoneyTalk", "PersonalFinance.json");

    public async Task<List<PersonalFinanceEntry>> GetEntriesAsync()
    {
        if (!File.Exists(_filePath)) return new();
        var encrypted = await File.ReadAllBytesAsync(_filePath);
        var json = ProtectedData.Unprotect(encrypted, optionalEntropy: null, DataProtectionScope.CurrentUser);
        var snapshot = JsonSerializer.Deserialize<PersonalFinanceSnapshot>(json, JsonOptions);
        return snapshot?.Entries ?? new();
    }

    public async Task SaveEntryAsync(PersonalFinanceEntry entry)
    {
        var entries = await GetEntriesAsync();
        if (entry.Id == Guid.Empty) entry.Id = Guid.NewGuid();
        var index = entries.FindIndex(x => x.Id == entry.Id);
        if (index >= 0) entries[index] = entry; else entries.Add(entry);
        await SaveAllAsync(entries);
    }

    public async Task UpdateStatusAsync(Guid id, PersonalEntryStatus status)
    {
        var entries = await GetEntriesAsync();
        var entry = entries.FirstOrDefault(x => x.Id == id);
        if (entry == null) return;
        entry.Status = status;
        if (entry.IsRecurring && (status == PersonalEntryStatus.Paid || status == PersonalEntryStatus.Received))
        {
            var nextDate = entry.Date.AddMonths(1);
            while (nextDate.Date <= DateTime.Today) nextDate = nextDate.AddMonths(1);
            entries.Add(new PersonalFinanceEntry
            {
                Type = entry.Type, Name = entry.Name, Category = entry.Category, Amount = entry.Amount,
                Date = nextDate, DueDate = entry.DueDate?.AddMonths(1), Status = PersonalEntryStatus.Planned,
                Notes = entry.Notes, IsRecurring = true, Recurrence = entry.Recurrence
            });
        }
        await SaveAllAsync(entries);
    }

    public async Task<int> ImportCsvAsync(string path)
    {
        var entries = await GetEntriesAsync();
        var known = entries.Where(x => !string.IsNullOrWhiteSpace(x.ImportKey))
            .Select(x => x.ImportKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var imported = 0;
        var lines = await File.ReadAllLinesAsync(path, Encoding.UTF8);
        if (lines.Length < 2) return 0;

        var headers = ParseCsvLine(lines[0]).Select((h, i) => (Name: h.Trim().ToLowerInvariant(), Index: i))
            .ToDictionary(x => x.Name, x => x.Index);
        int Find(params string[] names) => names.Select(n => headers.TryGetValue(n, out var i) ? i : -1).FirstOrDefault(i => i >= 0, -1);
        var dateCol = Find("date", "transaction date", "posted date");
        var descCol = Find("description", "name", "payee", "merchant", "memo");
        var amountCol = Find("amount", "transaction amount");
        var debitCol = Find("debit", "withdrawal");
        var creditCol = Find("credit", "deposit");
        if (dateCol < 0 || descCol < 0 || (amountCol < 0 && debitCol < 0 && creditCol < 0))
            throw new InvalidDataException("CSV needs Date and Description columns plus Amount, Debit, or Credit.");

        foreach (var line in lines.Skip(1).Where(x => !string.IsNullOrWhiteSpace(x)))
        {
            var cells = ParseCsvLine(line);
            string Cell(int i) => i >= 0 && i < cells.Count ? cells[i].Trim() : string.Empty;
            if (!DateTime.TryParse(Cell(dateCol), CultureInfo.CurrentCulture, DateTimeStyles.None, out var date)
                && !DateTime.TryParse(Cell(dateCol), CultureInfo.InvariantCulture, DateTimeStyles.None, out date)) continue;
            var description = Cell(descCol);
            if (string.IsNullOrWhiteSpace(description)) continue;

            decimal amount;
            if (amountCol >= 0)
            {
                if (!decimal.TryParse(Cell(amountCol), NumberStyles.Currency | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out amount)
                    && !decimal.TryParse(Cell(amountCol), NumberStyles.Currency | NumberStyles.AllowLeadingSign, CultureInfo.CurrentCulture, out amount)) continue;
            }
            else
            {
                var debit = decimal.TryParse(Cell(debitCol), NumberStyles.Currency, CultureInfo.InvariantCulture, out var d) ? d : 0m;
                var credit = decimal.TryParse(Cell(creditCol), NumberStyles.Currency, CultureInfo.InvariantCulture, out var c) ? c : 0m;
                amount = credit - debit;
            }

            var key = $"{date:yyyyMMdd}|{description.Trim().ToUpperInvariant()}|{amount.ToString(CultureInfo.InvariantCulture)}";
            if (!known.Add(key)) continue;
            entries.Add(new PersonalFinanceEntry
            {
                Type = amount >= 0 ? PersonalEntryType.Income : PersonalEntryType.Expense,
                Name = description,
                Category = "Imported",
                Amount = Math.Abs(amount),
                Date = date.Date,
                Status = amount >= 0 ? PersonalEntryStatus.Received : PersonalEntryStatus.Paid,
                ImportKey = key,
                Notes = "Imported from bank CSV"
            });
            imported++;
        }
        await SaveAllAsync(entries);
        return imported;
    }

    private async Task SaveAllAsync(List<PersonalFinanceEntry> entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
        var temp = _filePath + ".tmp";
        var json = JsonSerializer.SerializeToUtf8Bytes(new PersonalFinanceSnapshot { Entries = entries }, JsonOptions);
        var encrypted = ProtectedData.Protect(json, optionalEntropy: null, DataProtectionScope.CurrentUser);
        await File.WriteAllBytesAsync(temp, encrypted);
        File.Move(temp, _filePath, true);
    }

    private static List<string> ParseCsvLine(string line)
    {
        var result = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (ch == '"')
            {
                if (quoted && i + 1 < line.Length && line[i + 1] == '"') { cell.Append('"'); i++; }
                else quoted = !quoted;
            }
            else if (ch == ',' && !quoted) { result.Add(cell.ToString()); cell.Clear(); }
            else cell.Append(ch);
        }
        result.Add(cell.ToString());
        return result;
    }
}
