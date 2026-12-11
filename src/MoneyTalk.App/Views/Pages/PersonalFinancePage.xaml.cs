using Microsoft.Extensions.DependencyInjection;\nusing Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using MoneyTalk.App.Services;
using System.Globalization;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace MoneyTalk.App.Views.Pages;

public sealed partial class PersonalFinancePage : Page
{
    private readonly PersonalFinanceService _service = App.Services.GetRequiredService<PersonalFinanceService>();
    public DateTime Today => DateTime.Today;

    public PersonalFinancePage()
    {
        InitializeComponent();
        EntryDate.Date = DateTimeOffset.Now;
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        var entries = await _service.GetEntriesAsync();
        var start = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        var end = start.AddMonths(1);
        var month = entries.Where(x => x.Date >= start && x.Date < end).ToList();
        IncomeTotal.Text = month.Where(x => x.Type == PersonalEntryType.Income && x.Status == PersonalEntryStatus.Received).Sum(x => x.Amount).ToString("C");
        BillsTotal.Text = month.Where(x => x.Type == PersonalEntryType.Bill && x.Status != PersonalEntryStatus.Paid).Sum(x => x.Amount).ToString("C");
        SpendingTotal.Text = month.Where(x => x.Type == PersonalEntryType.Expense && x.Status == PersonalEntryStatus.Paid).Sum(x => x.Amount).ToString("C");
        var upcoming = entries.Where(x => (x.Type == PersonalEntryType.Bill || x.Type == PersonalEntryType.Income) &&
            x.Status != PersonalEntryStatus.Paid && x.Status != PersonalEntryStatus.Received &&
            (x.DueDate ?? x.Date).Date <= DateTime.Today.AddDays(30)).ToList();
        UpcomingTotal.Text = upcoming.Where(x => x.Type == PersonalEntryType.Bill).Sum(x => x.Amount).ToString("C");
        UpcomingList.ItemsSource = upcoming.OrderBy(x => x.DueDate ?? x.Date).Select(x => new EntryRow
        {
            Id = x.Id, Name = x.Name, AmountText = x.Amount.ToString("C"),
            Detail = $"{x.Type} · {(x.DueDate ?? x.Date):MMM d} · {x.Status}",
            ActionText = x.Type == PersonalEntryType.Income ? "Received" : "Paid"
        }).ToList();
        ActivityList.ItemsSource = entries.Where(x => x.Status == PersonalEntryStatus.Paid || x.Status == PersonalEntryStatus.Received)
            .OrderByDescending(x => x.Date).Take(12).Select(x => new EntryRow
            {
                Id = x.Id, Name = x.Name, AmountText = (x.Type == PersonalEntryType.Income ? "+" : "−") + x.Amount.ToString("C"),
                Detail = $"{x.Category} · {x.Date:MMM d, yyyy}"
            }).ToList();
    }

    private async void AddEntry_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(EntryName.Text) ||
            !decimal.TryParse(EntryAmount.Text, NumberStyles.Currency, CultureInfo.CurrentCulture, out var amount) || amount <= 0)
        {
            ShowStatus("Enter a name and a valid amount greater than zero.", InfoBarSeverity.Warning);
            return;
        }
        var type = EntryType.SelectedIndex switch
        {
            1 => PersonalEntryType.Income, 2 => PersonalEntryType.Expense,
            3 => PersonalEntryType.Debt, 4 => PersonalEntryType.Savings, _ => PersonalEntryType.Bill
        };
        var date = EntryDate.Date?.DateTime.Date ?? DateTime.Today;
        await _service.SaveEntryAsync(new PersonalFinanceEntry
        {
            Type = type, Name = EntryName.Text.Trim(),
            Category = string.IsNullOrWhiteSpace(EntryCategory.Text) ? "Other" : EntryCategory.Text.Trim(),
            Amount = amount, Date = date, DueDate = type == PersonalEntryType.Bill ? date : null,
            IsRecurring = RecurringCheck.IsChecked == true, Recurrence = "Monthly",
            Status = type == PersonalEntryType.Income || type == PersonalEntryType.Bill ? PersonalEntryStatus.Planned :
                type == PersonalEntryType.Expense ? PersonalEntryStatus.Paid : PersonalEntryStatus.Planned
        });
        EntryName.Text = EntryAmount.Text = EntryCategory.Text = string.Empty;
        RecurringCheck.IsChecked = false;
        ShowStatus("Entry saved.", InfoBarSeverity.Success);
        await RefreshAsync();
    }

    private async void MarkEntry_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: Guid id }) return;
        var entries = await _service.GetEntriesAsync();
        var entry = entries.FirstOrDefault(x => x.Id == id);
        if (entry == null) return;
        await _service.UpdateStatusAsync(id, entry.Type == PersonalEntryType.Income ? PersonalEntryStatus.Received : PersonalEntryStatus.Paid);
        await RefreshAsync();
    }

    private async void ImportCsv_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add(".csv");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindow));
        var file = await picker.PickSingleFileAsync();
        if (file == null) return;
        try
        {
            var count = await _service.ImportCsvAsync(file.Path);
            ShowStatus($"Imported {count} new transactions. Duplicate rows were skipped.", InfoBarSeverity.Success);
            await RefreshAsync();
        }
        catch (Exception ex) { ShowStatus(ex.Message, InfoBarSeverity.Error); }
    }

    private void ShowStatus(string message, InfoBarSeverity severity)
    {
        StatusBar.Message = message;
        StatusBar.Severity = severity;
        StatusBar.IsOpen = true;
    }

    private sealed class EntryRow
    {
        public Guid Id { get; init; }
        public string Name { get; init; } = "";
        public string Detail { get; init; } = "";
        public string AmountText { get; init; } = "";
        public string ActionText { get; init; } = "Done";
    }
}
