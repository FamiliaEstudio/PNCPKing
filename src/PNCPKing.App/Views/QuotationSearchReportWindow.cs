using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PNCPKing.Core.Quotations;
using PNCPKing.Infrastructure.Services;

namespace PNCPKing.App.Views;

internal sealed class QuotationSearchReportWindow : Window
{
    private readonly QuotationSearchJournal _journal;
    private readonly QuotationSearchJournal.SearchGroup? _item;
    private readonly ComboBox _period = new() { MinWidth = 250 };
    private readonly TextBox _preview = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(10) };
    private readonly Button _export = new() { Content = "Salvar PDF" };
    private bool _analytic, _exporting;
    private int _generation;
    private CancellationTokenSource? _exportCancellation;
    private readonly Button _cancelExport = new() { Content = "Cancelar exportação", Visibility = Visibility.Collapsed };

    internal QuotationSearchReportWindow(Window owner, QuotationSearchJournal journal, Guid? project,
        QuotationSearchJournal.SearchGroup? item = null)
    {
        Owner = owner;
        Title = item == null ? "Pesquisas da cotação" : "Pesquisa do item";
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Width = 720; Height = 590; MinWidth = 440; MinHeight = 350;
        _journal = journal; _item = item; _analytic = item != null;
        var root = new DockPanel { Margin = new Thickness(15) };
        Content = root;
        var top = new StackPanel();
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        if (item == null)
        {
            top.Children.Add(new TextBlock { Text = "Períodos encerrados nesta sessão" });
            _period.ItemsSource = journal.Periods(project);
            _period.SelectedIndex = _period.Items.Count - 1;
            top.Children.Add(_period);
            _period.SelectionChanged += (_, _) => RefreshPreview();
        }
        else
        {
            top.Children.Add(new TextBlock { Text = item.Item, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold });
            top.Children.Add(new TextBlock { Text = "Nota opcional do item (até 240 caracteres)" });
            var note = new TextBox { MaxLength = 240, Text = item.NoteText };
            note.TextChanged += (_, _) => item.SetNote(note.Text);
            note.LostKeyboardFocus += (_, _) => RefreshPreview();
            top.Children.Add(note);
        }
        var choices = new WrapPanel();
        top.Children.Add(choices);
        Add(choices, "Sintético", (_, _) => { _analytic = false; RefreshPreview(); });
        Add(choices, "Analítico", (_, _) => { _analytic = true; RefreshPreview(); });
        var bottom = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);
        if (item == null) Add(bottom, "Descartar período…", (_, _) =>
        {
            if (_exporting || _period.SelectedItem is not QuotationSearchJournal.Period p) return;
            if (MessageBox.Show(this, "Descartar da memória o período selecionado?", Title, MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            journal.Forget(p);
            _period.ItemsSource = journal.Periods(project);
            _period.SelectedIndex = _period.Items.Count - 1;
            RefreshPreview();
        });
        _export.Click += Save;
        bottom.Children.Add(_export);
        _cancelExport.Click += (_, _) => _exportCancellation?.Cancel();
        bottom.Children.Add(_cancelExport);
        Closed += (_, _) => _exportCancellation?.Cancel();
        Add(bottom, "Agora não", (_, _) => Close());
        root.Children.Add(_preview);
        Loaded += (_, _) => RefreshPreview();
    }

    private static void Add(Panel panel, string label, RoutedEventHandler click)
    {
        var button = new Button { Content = label, Margin = new Thickness(2, 5, 2, 5), Padding = new Thickness(10, 3, 10, 3) };
        button.Click += click;
        panel.Children.Add(button);
    }
    private Func<SearchReport>? Source() => _item is not null ? _item.Snapshot :
        _period.SelectedItem is QuotationSearchJournal.Period p ? () => _journal.Snapshot(p) : null;

    private async void RefreshPreview()
    {
        var generation = ++_generation;
        var source = Source();
        var analytic = _analytic;
        _export.IsEnabled = !_exporting && source != null;
        if (source == null) { _preview.Text = "Nenhum período encerrado nesta cotação."; return; }
        try
        {
            var text = await Task.Run(() => QuotationSearchReportPdf.Title(analytic) + Environment.NewLine + Environment.NewLine +
                QuotationSearchReportPdf.Preview(source(), analytic));
            if (generation == _generation) _preview.Text = text;
        }
        catch (Exception e) { if (generation == _generation) _preview.Text = "Prévia indisponível. " + e.Message; }
    }

    private async void Save(object sender, RoutedEventArgs args)
    {
        var source = Source();
        if (source == null || _exporting) return;
        var analytic = _analytic;
        _exporting = true;
        _export.IsEnabled = false;
        using var cancellation = new CancellationTokenSource();
        _exportCancellation = cancellation;
        try
        {
            var (snapshot, volumes) = await Task.Run(() =>
            {
                var report = source();
                return (report, QuotationSearchReportPdf.NeedsVolumes(report, analytic));
            }, cancellation.Token);
            if (!IsVisible || cancellation.IsCancellationRequested) return;
            var dialog = new SaveFileDialog
            {
                Filter = volumes ? "Volumes PDF em arquivo ZIP (*.zip)|*.zip" : "Relatório PDF (*.pdf)|*.pdf",
                DefaultExt = volumes ? ".zip" : ".pdf",
                FileName = volumes ? "Pesquisas-analitico-volumes.zip" : analytic ? "Pesquisas-analitico.pdf" : "Pesquisas-sintetico.pdf"
            };
            if (dialog.ShowDialog(this) != true) return;
            _cancelExport.Visibility = Visibility.Visible;
            var path = dialog.FileName;
            await Task.Run(() => QuotationSearchReportPdf.Write(path, snapshot, analytic, cancellation.Token));
            if (IsVisible) MessageBox.Show(this, (volumes ? "Volumes salvos em " : "PDF salvo em ") + path, Title);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception e) { if (IsVisible) MessageBox.Show(this, "Não foi possível salvar o relatório. " + e.Message, Title); }
        finally
        {
            _exporting = false;
            _exportCancellation = null;
            _cancelExport.Visibility = Visibility.Collapsed;
            if (IsVisible) RefreshPreview();
        }
    }
}
