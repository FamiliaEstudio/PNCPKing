using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using PNCPKing.App.Services;
using PNCPKing.App.Controls;
using PNCPKing.App.ViewModels;
using PNCPKing.Core.Models;
using PNCPKing.Core.Quotations;
using PNCPKing.Infrastructure.Services;

namespace PNCPKing.App.Views;

public partial class MainWindow : Window
{
    private const int WmGetMinMaxInfo = 0x0024;
    private const uint MonitorDefaultToNearest = 0x00000002;

    private void ClearMainReportItem_Click(object sender, RoutedEventArgs e) => MainReportItem.SelectedItem = null;

    private void ToggleSearchTracking_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedQuotationProject is not { } project || sender is not CheckBox box) return;
        var journal = _viewModel.SearchJournal;
        if (box.IsChecked == true)
        {
            var started = journal.Start(project.Id, project.Name);
            _viewModel.TrackingChanged();
            if (started) return;
            MessageBox.Show(this, "Os quatro períodos desta sessão estão ocupados. Escolha um período para exportar ou descartar.", "Acompanhamento");
            new QuotationSearchReportWindow(this, journal, null).ShowDialog();
            return;
        }

        var frozen = journal.Stop(project.Id);
        _viewModel.TrackingChanged();
        if (frozen != null) new QuotationSearchReportWindow(this, journal, project.Id).ShowDialog();
    }
    private void SearchPeriods_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedQuotationProject is { } project)
            new QuotationSearchReportWindow(this, _viewModel.SearchJournal, project.Id).ShowDialog();
    }

    internal static async void ShowItemReport(Window owner, MainViewModel main, Guid project, Guid item, QuotationItemViewModel? openItem = null)
    {
        QuotationSearchJournal.SearchGroup? group;
        try
        {
            group = openItem == null ? null : await openItem.ReportVisibleSearchAsync();
            group ??= await main.SearchJournal.LatestAsync(project, item);
        }
        catch (Exception e) { if (owner.IsVisible) MessageBox.Show(owner, "Não foi possível ler o relatório. " + e.Message, "Pesquisa do item"); return; }
        if (!owner.IsVisible || main.SelectedQuotationProject?.Id != project) return;
        if (group == null) { MessageBox.Show(owner, "Nenhuma pesquisa deste item está disponível. Com Acompanhamento desligado, emita o relatório na janela do item após pesquisar.", "Pesquisa do item"); return; }
        new QuotationSearchReportWindow(owner, main.SearchJournal, project, group).ShowDialog();
    }
    private void ItemReport_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedQuotationProject is { } p && _viewModel.SelectedQuotationLine is { } line)
            ShowItemReport(this, _viewModel, p.Id, line.Line.Id);
    }

    private readonly MainViewModel _viewModel;
    private readonly DataGridColumnLayoutService _columnLayouts;
    private readonly GuardMasterService _guardMasterService;
    private bool _shutdownInProgress;
    private bool _shutdownComplete;
    private int _manualBasketInteraction;

    public MainWindow(
        MainViewModel viewModel,
        DataGridColumnLayoutService columnLayouts,
        GuardMasterService guardMasterService)
    {
        _viewModel = viewModel;
        _columnLayouts = columnLayouts;
        _guardMasterService = guardMasterService;
        InitializeComponent();
        DataContext = viewModel;
        QueryTextBox.CommandBindings.Add(new CommandBinding(EditingCommands.ToggleInsert,
            (_, e) => e.Handled = true,
            (_, e) => { e.CanExecute = true; e.Handled = true; }));
        _viewModel.PropertyChanged += ViewModel_PropertyChanged;
        Closed += (_, _) => _viewModel.PropertyChanged -= ViewModel_PropertyChanged;
        MonitorAwareWindowBehavior.Attach(this);
        SourceInitialized += MainWindow_SourceInitialized;
        ItemResultsReader.PinRequested = row => ApplyPriceAction([(ItemSearchDisplayRow)row], ItemPriceAction.Pin);
        ItemResultsReader.BasketSelectionRequested = row => _viewModel.ToggleItemPriceBasketSelection((ItemSearchDisplayRow)row);
        ItemResultsReader.ClearRequested = row => _viewModel.ClearItemPriceRetention((ItemSearchDisplayRow)row);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            {
                GridReader.OpenFindIn(this);
                e.Handled = true;
            }
        };
        _columnLayouts.Register("item-results", ItemResultsGrid);
        _columnLayouts.Register("quotation-lines", QuotationLinesGrid);
        _columnLayouts.Register("quotation-baskets", QuotationBasketsGrid);
        _columnLayouts.Register("quotation-selected-references", SelectedBasketReferencesGrid);
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainViewModel.ItemSearchGeneration)) return;
        ItemResultsGrid.Items.SortDescriptions.Clear();
        foreach (var column in ItemResultsGrid.Columns) column.SortDirection = null;
    }

    private void OrganizeQuotationItems_Click(object sender, RoutedEventArgs e)
    {
        QuotationLinesGrid.Items.SortDescriptions.Clear();
        foreach (var column in QuotationLinesGrid.Columns) column.SortDirection = null;
    }

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        var source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        source?.AddHook(WindowMessageHook);
    }

    private static IntPtr WindowMessageHook(
        IntPtr hwnd,
        int message,
        IntPtr wParam,
        IntPtr lParam,
        ref bool handled)
    {
        if (message != WmGetMinMaxInfo || lParam == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        var monitorInfo = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref monitorInfo))
        {
            return IntPtr.Zero;
        }

        var info = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        info.MaxPosition.X = Math.Abs(monitorInfo.WorkArea.Left - monitorInfo.Monitor.Left);
        info.MaxPosition.Y = Math.Abs(monitorInfo.WorkArea.Top - monitorInfo.Monitor.Top);
        info.MaxSize.X = Math.Abs(monitorInfo.WorkArea.Right - monitorInfo.WorkArea.Left);
        info.MaxSize.Y = Math.Abs(monitorInfo.WorkArea.Bottom - monitorInfo.WorkArea.Top);
        Marshal.StructureToPtr(info, lParam, fDeleteOld: false);
        handled = true;
        return IntPtr.Zero;
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        if (_shutdownComplete)
        {
            base.OnClosing(e);
            return;
        }

        e.Cancel = true;
        base.OnClosing(e);
        if (_shutdownInProgress)
        {
            return;
        }

        _shutdownInProgress = true;
        IsEnabled = false;
        try
        {
            await _viewModel.ShutdownAsync().ConfigureAwait(true);
        }
        finally
        {
            _shutdownComplete = true;
            Close();
        }
    }

    private void ChooseColumns_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: DataGrid dataGrid })
        {
            return;
        }

        _columnLayouts.ShowChooser(this, dataGrid);
    }

    private void DropdownMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } button)
        {
            return;
        }

        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr handle, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo monitorInfo);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public NativePoint Reserved;
        public NativePoint MaxSize;
        public NativePoint MaxPosition;
        public NativePoint MinTrackSize;
        public NativePoint MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect WorkArea;
        public uint Flags;
    }

    private void CatalogDictionary_Click(object sender, RoutedEventArgs e) =>
        _viewModel.OpenCatalogDictionary(this);

    private void PncpGuard_Click(object sender, RoutedEventArgs e) =>
        new GuardWindow(_guardMasterService) { Owner = this }.ShowDialog();

    private void QuotationLinesGrid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.F2) return;
        _viewModel.RenameQuotationLineCommand.Execute(null);
        e.Handled = true;
    }

    private void QueryTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            if (!e.IsRepeat && _viewModel.SearchCommand.CanExecute(null))
                _viewModel.SearchCommand.Execute(null);
            return;
        }

        if (!SweetCodePopup.IsOpen || SweetCodeList.Items.Count == 0)
        {
            return;
        }

        if (e.Key is Key.Down or Key.Up)
        {
            var direction = e.Key == Key.Down ? 1 : -1;
            var current = SweetCodeList.SelectedIndex < 0 ? 0 : SweetCodeList.SelectedIndex;
            SweetCodeList.SelectedIndex = Math.Clamp(current + direction, 0, SweetCodeList.Items.Count - 1);
            SweetCodeList.ScrollIntoView(SweetCodeList.SelectedItem);
            e.Handled = true;
        }
        else if (e.Key == Key.Tab)
        {
            _viewModel.ApplySelectedSweetCode();
            QueryTextBox.CaretIndex = QueryTextBox.Text.Length;
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _viewModel.DismissSweetCodeSuggestions();
            e.Handled = true;
        }
    }

    private void SweetCodeList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        _viewModel.ApplySelectedSweetCode();
        QueryTextBox.Focus();
        QueryTextBox.CaretIndex = QueryTextBox.Text.Length;
    }

    private async void CreateManualBasket_Click(object sender, RoutedEventArgs e)
    {
        if (Interlocked.CompareExchange(ref _manualBasketInteraction, 1, 0) != 0)
        {
            AsyncCommandRuntime.ReportRejected();
            return;
        }

        try
        {
            var selected = _viewModel.GetSelectedBasketPrices();
            await _viewModel.CreateOrAppendManualBasketAsync(selected).ConfigureAwait(true);
        }
        catch (Exception exception) when (!AsyncCommandRuntime.IsCritical(exception))
        {
            AsyncCommandRuntime.Handle(exception);
        }
        finally
        {
            Interlocked.Exchange(ref _manualBasketInteraction, 0);
        }
    }

    private void PinSelectedPrices_Click(object sender, RoutedEventArgs e) =>
        ApplyPriceAction(ItemResultsGrid.SelectedItems.Cast<ItemSearchDisplayRow>().ToArray(), ItemPriceAction.Pin);

    private void ItemResultsGrid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled || e.IsRepeat || Keyboard.Modifiers != ModifierKeys.None ||
            e.OriginalSource is not (DataGrid or DataGridRow or DataGridCell)) return;

        if (e.Key == Key.Enter && _viewModel.SelectedBasketPriceCount > 0 && !_viewModel.IsFileBusy)
        {
            e.Handled = true;
            CreateManualBasket_Click(sender, e);
            return;
        }

        var action = e.Key switch
        {
            Key.F => ItemPriceAction.Pin,
            Key.C => ItemPriceAction.MarkForBasket,
            Key.S => ItemPriceAction.Clear,
            _ => (ItemPriceAction?)null
        };
        if (action is null) return;
        ApplyPriceAction(ItemResultsGrid.SelectedItems.Cast<ItemSearchDisplayRow>().ToArray(), action.Value);
        e.Handled = true;
    }

    private void MarkSelectedPrices_Click(object sender, RoutedEventArgs e) =>
        ApplyPriceAction(ItemResultsGrid.SelectedItems.Cast<ItemSearchDisplayRow>().ToArray(), ItemPriceAction.MarkForBasket);

    private void ClearSelectedPrices_Click(object sender, RoutedEventArgs e) =>
        ApplyPriceAction(ItemResultsGrid.SelectedItems.Cast<ItemSearchDisplayRow>().ToArray(), ItemPriceAction.Clear);

    private void ApplyPriceAction(IReadOnlyList<ItemSearchDisplayRow> rows, ItemPriceAction action)
    {
        if (rows.Count == 0) return;
        var selection = ItemResultsGrid.SelectedItems.Cast<ItemSearchDisplayRow>().ToArray();
        var current = ItemResultsGrid.SelectedItem;
        _viewModel.ApplyItemPriceAction(rows, action);
        var remaining = ItemResultsGrid.Items.Cast<ItemSearchDisplayRow>().ToHashSet();
        if (current is ItemSearchDisplayRow active && remaining.Contains(active)) ItemResultsGrid.SelectedItem = active;
        if (selection.Length == remaining.Count && selection.All(remaining.Contains))
        {
            ItemResultsGrid.SelectAll();
            return;
        }
        var restored = ItemResultsGrid.SelectedItems.Cast<ItemSearchDisplayRow>().ToHashSet();
        foreach (var row in selection)
            if (remaining.Contains(row) && restored.Add(row)) ItemResultsGrid.SelectedItems.Add(row);
    }

    private void QuotationLinesGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (QuotationLinesGrid.SelectedItem is QuotationLineDisplay)
        {
            _viewModel.OpenSelectedQuotationItem();
        }
    }

    private void MainScopeInBasket_Click(object sender, RoutedEventArgs e) =>
        _viewModel.QuotationReferenceScope = ReferenceViewScope.InBasket;

    private void MainScopeOutside_Click(object sender, RoutedEventArgs e) =>
        _viewModel.QuotationReferenceScope = ReferenceViewScope.EligibleOutsideBasket;

    private void MainScopeRejected_Click(object sender, RoutedEventArgs e) =>
        _viewModel.QuotationReferenceScope = ReferenceViewScope.RejectedOrDuplicate;

    private void MainScopeAll_Click(object sender, RoutedEventArgs e) =>
        _viewModel.QuotationReferenceScope = ReferenceViewScope.All;

    private void MainReferences_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        var source = e.OriginalSource as DependencyObject;
        while (source is not null && source is not DataGridRow)
        {
            source = System.Windows.Media.VisualTreeHelper.GetParent(source);
        }

        if (source is DataGridRow row)
        {
            SelectedBasketReferencesGrid.SelectedItem = row.Item;
            row.IsSelected = true;
        }
    }

    private void MainReferenceActions_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: QuotationPriceDisplayRow row } button)
        {
            _viewModel.SelectedVisibleQuotationReference = row;
            MainReferenceContextMenu.PlacementTarget = button;
            MainReferenceContextMenu.Placement =
                System.Windows.Controls.Primitives.PlacementMode.Bottom;
            MainReferenceContextMenu.IsOpen = true;
        }
    }

    private void MainReferenceOpen_Click(object sender, RoutedEventArgs e)
    {
        var row = _viewModel.SelectedVisibleQuotationReference;
        if (row is not null)
        {
            _viewModel.OpenQuotationReferenceCommand.Execute(row.ReferenceDisplay);
        }
    }

    private void MainReferenceDocuments_Click(object sender, RoutedEventArgs e)
    {
        var row = _viewModel.SelectedVisibleQuotationReference;
        if (row is not null)
        {
            _viewModel.AccessQuotationDocumentsCommand.Execute(row.ReferenceDisplay);
        }
    }

    private void MainReferenceRelevant_Click(object sender, RoutedEventArgs e)
    {
        var row = _viewModel.SelectedVisibleQuotationReference;
        if (row is not null)
        {
            _viewModel.OpenSelectedQuotationReferenceDocuments(row.Id);
        }
    }

    private async void MainReferenceToggle_Click(object sender, RoutedEventArgs e)
    {
        var row = _viewModel.SelectedVisibleQuotationReference;
        if (row is not null)
        {
            await ToggleMainReferenceAsync(row, !row.IsInSelectedBasket).ConfigureAwait(true);
        }
    }

    private async void MainUseMean_Click(object sender, RoutedEventArgs e) =>
        await SetMainAggregationMethodAsync(QuotationAggregationMethod.Mean).ConfigureAwait(true);

    private async void MainUseMedian_Click(object sender, RoutedEventArgs e) =>
        await SetMainAggregationMethodAsync(QuotationAggregationMethod.Median).ConfigureAwait(true);

    private async Task SetMainAggregationMethodAsync(QuotationAggregationMethod method)
    {
        try
        {
            await _viewModel.SetSelectedBasketAggregationMethodAsync(method).ConfigureAwait(true);
        }
        catch (Exception exception)
        {
            await DiagnosticEmailDialog.ShowErrorAsync(exception, exception.Message, "Critério da cesta", this);
        }
    }

    private async void MainReferenceFactor_Click(object sender, RoutedEventArgs e) =>
        await EditMainPriceConversionAsync(multiply: false).ConfigureAwait(true);

    private async void MainReferenceMultiply_Click(object sender, RoutedEventArgs e) =>
        await EditMainPriceConversionAsync(multiply: true).ConfigureAwait(true);

    private async Task EditMainPriceConversionAsync(bool multiply)
    {
        var title = multiply ? "Multiplicar preço por" : "Dividir preço por";
        var row = _viewModel.SelectedVisibleQuotationReference;
        if (row is null || !row.IsInSelectedBasket)
        {
            MessageBox.Show(this, "Selecione um preço da cesta atual.", title,
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var prompt = new TextPromptWindow(
            title,
            multiply ? "Multiplicar o preço original por (positivo, até seis casas decimais):" : row.PriceDivisorPrompt,
            multiply ? row.PriceMultiplierInput : row.PriceDivisorInput)
        {
            Owner = this
        };
        if (prompt.ShowDialog() != true)
        {
            return;
        }

        if (!decimal.TryParse(prompt.Value, NumberStyles.Number, CultureInfo.CurrentCulture, out var factor))
        {
            var message = multiply ? "O multiplicador não é válido." : "O divisor não é válido.";
            MessageBox.Show(this, message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        await SetMainPriceConversionAsync(factor, multiply).ConfigureAwait(true);
    }

    private async void MainReferenceResetFactor_Click(object sender, RoutedEventArgs e) =>
        await SetMainPriceConversionAsync(1m, multiply: false).ConfigureAwait(true);

    private async Task SetMainPriceConversionAsync(decimal factor, bool multiply)
    {
        try
        {
            if (multiply)
                await _viewModel.SetSelectedReferenceConversionFactorAsync(factor).ConfigureAwait(true);
            else
                await _viewModel.SetSelectedReferencePriceDivisorAsync(factor).ConfigureAwait(true);
        }
        catch (Exception exception)
        {
            var title = multiply ? "Multiplicar preço por" : "Dividir preço por";
            await DiagnosticEmailDialog.ShowErrorAsync(exception, exception.Message, title, this);
        }
    }

    private async void MainMembership_Click(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: QuotationPriceDisplayRow row } checkBox)
        {
            await ToggleMainReferenceAsync(row, checkBox.IsChecked == true).ConfigureAwait(true);
        }
    }

    private async Task ToggleMainReferenceAsync(
        QuotationPriceDisplayRow row,
        bool include)
    {
        if (!include &&
            _viewModel.SelectedQuotationBasket?.Source.IsManual == false &&
            MessageBox.Show(
                this,
                "A cesta automática será preservada e será criada uma cópia manual sem este preço. Continuar?",
                "Editar cesta automática",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            row.IsInSelectedBasket = true;
            return;
        }

        try
        {
            await _viewModel.SetQuotationReferenceMembershipAsync(row, include).ConfigureAwait(true);
        }
        catch (Exception exception)
        {
            await DiagnosticEmailDialog.ShowErrorAsync(exception, exception.Message, "Editar cesta", this);
        }
    }

    private void MainReferenceOpenItem_Click(object sender, RoutedEventArgs e) =>
        _viewModel.OpenSelectedQuotationItem();

}
