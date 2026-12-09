using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

using DocSorter.Core.RegistryReview;

namespace DocSorter.App.RegistryReview;

public partial class RegistryReviewWindow : Window
{
    private ReviewItem[] items = [];
    private string? fingerprint;
    private bool busy;
    private bool bindingCandidate;

    private readonly Evidence[] evidence;
    private readonly string initialPath;

    internal RegistryReviewWindow(RegistryBatch batch, string initialPath)
    {
        evidence = batch.Documents;
        this.initialPath = initialPath;
        InitializeComponent();
        EvidenceSummary.Text = $"К сверке: {evidence.Length}. Пропущено: {batch.Skipped} " +
            "(дубли, ошибки или документы без номера либо контейнера).";
        Loaded += async (_, _) =>
        {
            if (File.Exists(this.initialPath) &&
                string.Equals(Path.GetExtension(this.initialPath), ".xlsx", StringComparison.OrdinalIgnoreCase))
                await LoadRegistry(this.initialPath);
        };
    }

    private async void ChooseRegistry(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Книга Excel (*.xlsx)|*.xlsx" };
        if (dialog.ShowDialog(this) == true)
            await LoadRegistry(dialog.FileName);
    }

    private async Task LoadRegistry(string path)
    {
        ResetResults();
        Sheets.ItemsSource = null;
        RegistryPath.Text = "";
        await RunWork("Читаю список листов…", async () =>
        {
            var sheets = await Task.Run(() => Reconciliation.ListSheets(path));
            RegistryPath.Text = path;
            Sheets.ItemsSource = sheets;
            Sheets.SelectedIndex = 0;
            Status.Text = "Выбери лист и запусти сверку.";
        });
    }

    private void InputsChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded)
            ResetResults();
    }

    private async void RunReconciliation(object sender, RoutedEventArgs e) => await Compare();

    private async Task Compare()
    {
        if (Sheets.SelectedItem is not RegistrySheet sheet || busy)
            return;
        var registry = RegistryPath.Text;

        ResetResults();
        await RunWork("Сопоставляю данные…", async () =>
        {
            var result = await Task.Run(() =>
            {
                var hash = SessionExport.Fingerprint(registry);
                var rows = Reconciliation.ReadRegistry(registry, sheet);

                var matches = Reconciliation.Match(rows, evidence);
                if (SessionExport.Fingerprint(registry) != hash)
                    throw new InvalidOperationException("Реестр изменился во время сверки. Повтори попытку.");
                return (hash, matches);
            });
            fingerprint = result.hash;
            items = result.matches.Select(match => new ReviewItem(match)).ToArray();
            foreach (var item in items)
                item.PropertyChanged += (_, _) => RefreshSummary();
            Results.ItemsSource = items;
            Status.Text = items.Length == 0 ? "В текущей обработке нет документов для сверки." : "Отметь правки, которые нужно перенести в копию.";
            RefreshSummary();
        });
    }

    private void ResultSelected(object sender, SelectionChangedEventArgs e)
    {
        if (Candidates is null)
            return;
        bindingCandidate = true;
        var item = Results.SelectedItem as ReviewItem;
        Detail.Text = item?.Reason ?? "Выбери строку, чтобы увидеть причину решения.";
        Candidates.ItemsSource = item?.Choices;
        Candidates.SelectedItem = item?.Selected;
        Candidates.Visibility = item?.Choices.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        bindingCandidate = false;
    }

    private void CandidateSelected(object sender, SelectionChangedEventArgs e)
    {
        if (!bindingCandidate && Results.SelectedItem is ReviewItem item && Candidates.SelectedItem is Candidate choice)
        {
            item.Select(choice);
            Detail.Text = item.Reason;
        }
    }

    private async void ExportApproved(object sender, RoutedEventArgs e)
    {
        if (busy || fingerprint is not string hash || Sheets.SelectedItem is not RegistrySheet sheet)
            return;
        var edits = items.Where(item => item.Approved && item.CanApprove).Select(item => item.ToEdit()).ToArray();
        if (edits.Length == 0)
            return;
        var dialog = new OpenFolderDialog { Title = "Куда сохранить папку с результатами" };
        if (dialog.ShowDialog(this) != true)
            return;
        var registry = RegistryPath.Text;
        await RunWork("Проверяю исходник и сохраняю копию…", async () =>
        {
            var destination = await Task.Run(() => SessionExport.Save(registry, hash, dialog.FolderName, sheet, edits));
            Status.Text = $"Сохранено {edits.Length}. {destination}";
        });
    }

    private async Task RunWork(string message, Func<Task> work)
    {
        if (busy)
            return;
        busy = true;
        IsEnabled = false;
        Status.Text = message;
        RefreshSummary();
        try { await work(); }
        catch (Exception error) { Status.Text = error.Message; }
        finally
        {
            busy = false;
            IsEnabled = true;
            RefreshSummary();
        }
    }

    private void ResetResults()
    {
        items = [];
        fingerprint = null;
        Results.ItemsSource = null;
        RefreshSummary();
    }

    private void RefreshSummary()
    {
        var approved = items.Count(item => item.Approved && item.CanApprove);
        Summary.Text = fingerprint is null
            ? "Выбери рабочий реестр и лист."
            : $"Строк: {items.Length}     Доступно для подтверждения: {items.Count(item => item.CanApprove)}     Отмечено: {approved}";
        RunButton.IsEnabled = !busy && Sheets.SelectedItem is RegistrySheet &&
                              RegistryPath.Text.Length > 0 && evidence.Length > 0;
        ExportButton.IsEnabled = !busy && approved > 0;
    }
}

internal sealed record Candidate(RegistryRow Row)
{
    public string Display => $"{Row.Address} · сделка {Row.Deal}";
}

internal sealed class ReviewItem : INotifyPropertyChanged
{
    private readonly Proposal proposal;
    private bool approved;

    public ReviewItem(Proposal proposal)
    {
        this.proposal = proposal;
        Choices = proposal.Status == Reconciliation.Ambiguous
            ? proposal.Candidates.Select(row => new Candidate(row)).ToArray()
            : [];
    }

    public Candidate[] Choices { get; }
    public Candidate? Selected { get; private set; }
    private RegistryRow? Row => Selected?.Row ?? proposal.Row;
    public string Container => proposal.ReadContainer ?? proposal.Evidence.Container;
    public string RegistryContainer => Row?.Container ?? "";
    public string Deal => Row?.Deal ?? proposal.Evidence.Deal;
    public string Address => Row?.Address ?? "";
    public string Existing => Row?.Existing ?? "";
    public string Incoming => $"{proposal.Evidence.Type}: {proposal.Evidence.Number}";
    public string Source => proposal.Evidence.Source;
    public string Reason => proposal.IsDisplayOnly ? proposal.Reason
        : Selected is null ? proposal.Reason
        : $"Выбрана ячейка {Address}. {(!CanApprove ? "В ячейке уже есть значение." : "Проверь документ и подтверди правку.")}";
    public string Label => proposal.IsDisplayOnly ? "Только просмотр" : Selected is not null ? (CanApprove ? "Выбрано вручную" : "Ячейка занята") : proposal.Status switch
    {
        Reconciliation.Proposed => "К подтверждению",
        Reconciliation.Review => "Проверь сделку",
        Reconciliation.Ambiguous => "Несколько строк",
        Reconciliation.Conflict => "Конфликт",
        Reconciliation.Unmatched => "Строка не найдена",
        Reconciliation.Unchanged => "Уже внесено",
        Reconciliation.Duplicate => "Дубликат",
        _ => proposal.Status
    };
    public bool CanApprove => !proposal.IsDisplayOnly && Row is not null && string.IsNullOrEmpty(Row.Existing) &&
        (Selected is not null || proposal.Status is Reconciliation.Proposed or Reconciliation.Review);
    public bool Approved
    {
        get => approved;
        set
        {
            approved = value && CanApprove;
            PropertyChanged?.Invoke(this, new(nameof(Approved)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public void Select(Candidate candidate)
    {
        Selected = candidate;
        approved = false;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    public CellEdit ToEdit()
    {
        if (!CanApprove) throw new InvalidOperationException("Правка недоступна для записи.");
        return new CellEdit(Address, Existing, proposal.Evidence.Number, $"{proposal.Evidence.Type}: {Source}");
    }
}

