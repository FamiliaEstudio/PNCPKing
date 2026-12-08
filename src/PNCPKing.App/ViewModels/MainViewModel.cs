using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using PNCPKing.App.Services;
using PNCPKing.Core.Interfaces;
using PNCPKing.Core.Models;
using PNCPKing.Core.Search;
using PNCPKing.Infrastructure.Api;
using PNCPKing.Infrastructure.Data;
using PNCPKing.Infrastructure.Services;

namespace PNCPKing.App.ViewModels;

public enum ResultsWorkspace
{
    Search,
    Quotations
}

public sealed partial class MainViewModel : ObservableObject, IAsyncDisposable
{
    private const int ContractPageSize = 20;

    private readonly IContractRepository _repository;
    private readonly PreflightService _preflightService;
    private readonly SyncService _syncService;
    private readonly AutoSyncCoordinator _autoSyncCoordinator;
    private readonly PncpRequestScheduler _requestScheduler;
    private readonly IPriceCacheRepository _priceCacheRepository;
    private readonly PriceCacheService _priceCacheService;
    private readonly NationalPriceIndexService _nationalPriceIndexService;
    private readonly ItemHydrationService _hydrationService;
    private readonly ItemSearchSessionService _itemSearchService;
    private readonly ItemSearchSessionService _transientItemSearchService;
    private readonly IQuotationItemSearchService _quotationItemSearchService;
    private readonly BackupService _backupService;
    private readonly IPncpRequestTelemetry _telemetry;
    private readonly ISweetCodeRepository _sweetCodeRepository;
    private readonly IContractDocumentService _documentService;
    private readonly IContractRelevantPageService _relevantPageService;
    private readonly IQuotationEvidenceExportService _evidenceService;
    private readonly IInternetPriceService _internetPriceService;
    private readonly IInternetEvidenceStore _internetEvidenceStore;
    private readonly IWindowCaptureService _windowCaptureService;
    private readonly IPdfPageRasterizer _pdfPageRasterizer;
    private readonly IDisposable _documentResources;
    private readonly DataGridColumnLayoutService _columnLayouts;
    private readonly string _dataFolder;
    private readonly IAiQuotationDraftService _aiDraftService;
    private readonly IAiCostEstimator _aiCostEstimator;
    private readonly IAiCredentialStore _aiCredentialStore;
    private readonly IAiDraftCache _aiDraftCache;
    private readonly IAiPromptRefinementService _aiPromptRefinementService;
    private readonly ITimedQuotationAutomationService _timedQuotationAutomation;
    private readonly AppSettingsService _settingsService;
    private readonly DesktopShortcutService _desktopShortcutService;
    private readonly AppDiagnosticLog _diagnosticLog;
    private readonly AppPerformanceTelemetry _performanceTelemetry;
    private readonly AdaptiveMaintenanceCoordinator _maintenanceCoordinator;
    private readonly UiBatchBuffer<ItemSearchDisplayRow> _itemResultBuffer;
    private readonly HashSet<string> _localPendingApplyKeys = [];
    private long _localApplyStarted;
    private int _localApplyGeneration;
    private int _localAppliedRows;
    private readonly DispatcherTimer _maintenanceTimer;
    private readonly DispatcherTimer _healthTimer;
    private readonly HashSet<string> _visibleItemKeys = new(StringComparer.Ordinal);
    private readonly HashSet<string> _currentItemResultKeys = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ItemSearchDisplayRow> _retainedItemRows = new(StringComparer.Ordinal);
    private CancellationTokenSource? _indexCancellation;
    private CancellationTokenSource? _contractSearchCancellation;
    private CancellationTokenSource? _contractCountCancellation;
    private CancellationTokenSource? _selectedContractCacheCancellation;
    private CancellationTokenSource? _visibleIdleResumeCancellation;
    private CancellationTokenSource? _aggressivePriceCacheIterationCancellation;
    private CancellationTokenSource? _priceCancellation;
    private CancellationTokenSource? _foregroundCancellation;
    private CancellationTokenSource? _documentCancellation;
    private CancellationTokenSource? _fileOperationCancellation;
    private IDisposable? _backgroundCacheSuppression;
    private SearchQuery? _activeSearchQuery;
    private ItemSearchLocalSummary? _localItemSearchSummary;
    private SearchExpression? _activeItemSearchExpression;
    private int _localPricePage;
    private PriceCacheLocalCursor? _localPriceCursor;
    private bool _isLocalPricePageLoading;
    private bool _localPricesNeedRefresh;
    private int _localPriceDataVersion;
    private bool _contractResultsLoaded;
    private int _contractResultsGeneration;
    private int _loadingContractResultsGeneration = -1;
    private bool _hasMoreLocalPriceRows;
    private int _localPriceRowsLoaded;
    private ItemSearchResultCursor? _temporaryPriceCursor;
    private bool _temporaryPricePagingStarted;
    private bool _hasMoreTemporaryPriceRows;
    private int _temporaryPriceRowsLoaded;
    private bool _remotePriceExpansionStarted;
    private bool _isStalePriceRevalidationActive;
    private bool _restartPriceSessionOnNextExpansion;
    private int _activeExpansionRemaining;
    private bool _activeExpansionExhaustive;
    private int _priceRunGeneration;
    private PncpRequestTelemetrySnapshot? _searchTelemetryBaseline;
    private string _queryText = string.Empty;
    private SearchGeoFilter _selectedGeoFilter = SearchGeoFilter.All;
    private SearchSortOption _selectedSortOption;
    private DateRangeOption _selectedDateRange;
    private DateTime? _customStartDate;
    private DateTime? _customEndDate;
    private ContractRecord? _selectedContract;
    private ItemSearchDisplayRow? _selectedItemSearchRow;
    private string _statusText = "Pronto";
    private string _datasetSummary = "Nenhuma carga concluída.";
    private string _coverageSummary = "Cobertura dos últimos 11 meses: aguardando leitura";
    private string _preflightSummary = "Calcule o tamanho antes de iniciar a primeira carga nacional.";
    private string _itemSummary = "Selecione uma contratação para consultar seu cache permanente.";
    private string _itemSearchSummary = "Digite um objeto para pesquisar também dentro dos itens.";
    private string _minimumPriceText = string.Empty;
    private string _maximumPriceText = string.Empty;
    private bool _isIndexBusy;
    private int _indexUpdateStage;
    private bool _manualUpdateRunning;
    private int _manualUpdateCycle;
    private DateTimeOffset? _manualUpdateRetryAt;
    private double _manualUpdateProgress;
    private bool _isIndexPaused;
    private bool _canPauseIndex;
    private bool _indexPausedByUser;
    private bool _indexPausedForMemoryPressure;
    private bool _isPriceBusy;
    private bool _isResultPageLoading;
    private bool _priceOperationUsesNetwork;
    private bool _isForegroundBusy;
    private bool _isFileBusy;
    private bool _isDocumentBusy;
    private double _operationProgress;
    private string _fileOperationProgressText = "Operação de arquivo inativa";
    private bool _isFileOperationIndeterminate;
    private bool _canCancelFileOperation;
    private double _priceSearchProgress;
    private double _documentProgress;
    private string _documentProgressText = "Documentos: inativos";
    private int _currentContractPage = 1;
    private long _contractSearchTotal;
    private bool _contractSearchCountPending;
    private bool _contractSearchCountExact;
    private bool _contractPageHasMore;
    private int _contractSearchGeneration;
    private int _currentItemPage;
    private bool _hasMoreItemCandidates;
    private int _batchCount = ItemSearchDefaults.InitialBatchCount;
    private bool _searchUntilCandidateSetExhausted;
    private ResultsWorkspace _selectedResultsWorkspace = ResultsWorkspace.Search;
    private bool _isContractsPanelOpen;
    private int _contractPanelViewIndex;
    private int _selectedContractCacheGeneration;
    private bool _isMaintenancePanelOpen;
    private bool _isDesktopShortcutEnabled;
    private readonly HashSet<string> _openedMaintenanceIssues = new(StringComparer.Ordinal);
    private PreflightEstimate? _preflight;
    private bool _automaticMaintenanceRunning;
    private DateTimeOffset _nextMaintenanceAllowedAt;
    private DateOnly? _lastOptimizeDate;
    private SystemResourcePressure _aggressivePriceCacheResourcePressure;
    private string _maintenanceActivityText = "Manutenção: aguardando ociosidade";
    private string _resourceStatusText = "RAM física: verificando…";
    private string _interfaceIndicatorText = "Interface: medindo";
    private string _interfaceIndicatorBrush = "#6B7280";
    private string _interfaceIndicatorDetails = "Coletando os primeiros dados da interface.";
    private string _pncpIndicatorText = "PNCP: aguardando";
    private string _pncpIndicatorBrush = "#6B7280";
    private string _pncpIndicatorDetails = "Aguardando chamadas concluídas ao PNCP.";
    private bool _isItemSearchActive;
    private bool _sweetCodeEnabled;
    private bool _isApplicationReady;
    private bool _isInitializing = true;
    private string _startupStatus = "Abrindo o PNCP King…";
    private double _startupProgress;
    private readonly CancellationTokenSource _startupCancellation = new();
    private bool _quotationsInitialized;
    private bool _indexPausedForVisibleActivity;
    private bool _catalogPausedForVisibleActivity;
    private string? _selectedSweetCodeSuggestion;
    private bool _disposed;
    private SweetCodeLibrary _sweetCodeLibrary = new(true, []);

    public MainViewModel(
        IContractRepository repository,
        PreflightService preflightService,
        SyncService syncService,
        AutoSyncCoordinator autoSyncCoordinator,
        PncpRequestScheduler requestScheduler,
        IPriceCacheRepository priceCacheRepository,
        PriceCacheService priceCacheService,
        NationalPriceIndexService nationalPriceIndexService,
        ItemHydrationService hydrationService,
        ItemSearchSessionService itemSearchService,
        ItemSearchSessionService transientItemSearchService,
        IQuotationItemSearchService quotationItemSearchService,
        BackupService backupService,
        QuotationService quotationService,
        IQuotationWorkbookService quotationWorkbookService,
        IQuotationWordService quotationWordService,
        IQuotationWorkbookImportService quotationWorkbookImportService,
        IQuotationPackageService quotationPackageService,
        ICatalogRepository catalogRepository,
        CatalogSyncService catalogSyncService,
        ICatalogSearchService catalogSearchService,
        IPncpRequestTelemetry telemetry,
        ISweetCodeRepository sweetCodeRepository,
        IContractDocumentService documentService,
        IContractRelevantPageService relevantPageService,
        IQuotationEvidenceExportService evidenceService,
        IInternetPriceService internetPriceService,
        IInternetEvidenceStore internetEvidenceStore,
        IWindowCaptureService windowCaptureService,
        IPdfPageRasterizer pdfPageRasterizer,
        IDisposable documentResources,
        DataGridColumnLayoutService columnLayouts,
        IAiQuotationDraftService aiDraftService,
        IAiCostEstimator aiCostEstimator,
        IAiCredentialStore aiCredentialStore,
        IAiDraftCache aiDraftCache,
        IAiPromptRefinementService aiPromptRefinementService,
        ITimedQuotationAutomationService timedQuotationAutomation,
        AppSettingsService settingsService,
        DesktopShortcutService desktopShortcutService,
        bool desktopShortcutEnabled,
        int catalogRefreshIntervalDays,
        string dataFolder,
        AppDiagnosticLog diagnosticLog,
        AppPerformanceTelemetry performanceTelemetry,
        AdaptiveMaintenanceCoordinator maintenanceCoordinator,
        SqliteCalibrationService calibrationService)
    {
        _repository = repository;
        _preflightService = preflightService;
        _syncService = syncService;
        _autoSyncCoordinator = autoSyncCoordinator;
        _requestScheduler = requestScheduler;
        _priceCacheRepository = priceCacheRepository;
        _priceCacheService = priceCacheService;
        _nationalPriceIndexService = nationalPriceIndexService;
        _hydrationService = hydrationService;
        _itemSearchService = itemSearchService;
        _transientItemSearchService = transientItemSearchService;
        _quotationItemSearchService = quotationItemSearchService;
        _backupService = backupService;
        _settingsService = settingsService;
        _desktopShortcutService = desktopShortcutService;
        _isDesktopShortcutEnabled = desktopShortcutEnabled;
        InitializeQuotation(
            quotationService,
            quotationWorkbookService,
            quotationWordService,
            quotationWorkbookImportService,
            quotationPackageService);
        InitializeCatalog(
            catalogRepository,
            catalogSyncService,
            catalogSearchService,
            catalogRefreshIntervalDays);
        InitializePriceCache();
        InitializeNationalPriceIndex();
        _telemetry = telemetry;
        _sweetCodeRepository = sweetCodeRepository;
        _documentService = documentService;
        _relevantPageService = relevantPageService;
        _evidenceService = evidenceService;
        _internetPriceService = internetPriceService;
        _internetEvidenceStore = internetEvidenceStore;
        _windowCaptureService = windowCaptureService;
        _pdfPageRasterizer = pdfPageRasterizer;
        _documentResources = documentResources;
        _columnLayouts = columnLayouts;
        _aiDraftService = aiDraftService;
        _aiCostEstimator = aiCostEstimator;
        _aiCredentialStore = aiCredentialStore;
        _aiDraftCache = aiDraftCache;
        _aiPromptRefinementService = aiPromptRefinementService;
        _timedQuotationAutomation = timedQuotationAutomation;
        _dataFolder = dataFolder;
        _diagnosticLog = diagnosticLog;
        _performanceTelemetry = performanceTelemetry;
        _maintenanceCoordinator = maintenanceCoordinator;
        _calibrationService = calibrationService;
        _selectedResourceProfile = calibrationService.Connections.SelectedResourceProfile;
        _itemResultBuffer = new UiBatchBuffer<ItemSearchDisplayRow>(rows =>
        {
            using var span = _performanceTelemetry.Begin("ui", "item-results-batch-apply");
            foreach (var row in rows)
            {
                ItemSearchRows.Add(row);
                if (_localApplyGeneration == Volatile.Read(ref _contractSearchGeneration) &&
                    _localPendingApplyKeys.Remove(RowKey(row)))
                {
                    _localAppliedRows++;
                    if (_localAppliedRows is 1 or 10)
                        _performanceTelemetry.Record("price-search",
                            _localAppliedRows == 1 ? "local-first-applied-row" : "local-ten-applied-rows",
                            Stopwatch.GetElapsedTime(_localApplyStarted), _localAppliedRows);
                }
            }

            span.Complete(rows.Count);
        });

        GeoFilters = BuildGeoFilters();
        SortOptions =
        [
            new SearchSortOption("Relevância", SearchSort.Relevance),
            new SearchSortOption("Mais recentes", SearchSort.Newest),
            new SearchSortOption("Mais próximas", SearchSort.Nearest)
        ];
        _selectedSortOption = SortOptions[1];
        DateRanges =
        [
            new DateRangeOption("Últimos 7 dias", 7),
            new DateRangeOption("Últimos 30 dias", 30),
            new DateRangeOption("Últimos 90 dias", 90),
            new DateRangeOption("Últimos 180 dias", 180),
            new DateRangeOption("Últimos 10 meses", null, Months: 10),
            new DateRangeOption("Últimos 11 meses", null, Months: DataWindow.Months),
            new DateRangeOption("Datas personalizadas", null, true)
        ];
        _selectedDateRange = DateRanges[5];
        var today = DateTime.Today;
        _customStartDate = DataWindow.Start(DateOnly.FromDateTime(today)).ToDateTime(TimeOnly.MinValue);
        _customEndDate = today;

        SearchCommand = new AsyncRelayCommand(
            () => SearchAsync(resetSession: true, restartPriceSession: false, userSearch: true),
            () => !IsAnyAggressivePncpMode && !IsFileBusy && !_isResultPageLoading,
            allowConcurrentExecutions: true);
        RestartItemSearchCommand = new AsyncRelayCommand(
            RestartItemSearchAsync,
            () => !IsAnyAggressivePncpMode && !IsFileBusy && !IsPriceBusy && !_isResultPageLoading &&
                  !string.IsNullOrWhiteSpace(QueryText));
        PreviousContractPageCommand = new AsyncRelayCommand(
            () => ChangeContractPageAsync(CurrentContractPage - 1),
            () => !IsFileBusy && CurrentContractPage > 1 && _activeSearchQuery is not null);
        NextContractPageCommand = new AsyncRelayCommand(
            () => ChangeContractPageAsync(CurrentContractPage + 1),
            () => !IsFileBusy && _contractPageHasMore && _activeSearchQuery is not null);
        CalculateExactContractCountCommand = new AsyncRelayCommand(
            CalculateExactContractCountAsync,
            () => !IsFileBusy && _activeSearchQuery is not null &&
                  !_contractSearchCountExact && !_contractSearchCountPending);
        CancelExactContractCountCommand = new RelayCommand(
            () => _contractCountCancellation?.Cancel(),
            () => _contractSearchCountPending && _contractCountCancellation is not null);
        LoadNextItemPageCommand = new AsyncRelayCommand(
            LoadNextItemPageAsync,
            () => !IsFileBusy && !IsPriceBusy && !_isResultPageLoading && !_isLocalPricePageLoading && HasMoreStoredPriceRows);
        FireBatchesCommand = new AsyncRelayCommand(
            FireBatchesAsync,
            () => !IsCompoundSearch && !IsAnyAggressivePncpMode && !IsFileBusy && !IsPriceBusy && !_isLocalPricePageLoading && _isItemSearchActive);
        ApplyPriceFilterCommand = new AsyncRelayCommand(
            ApplyPriceFilterAsync,
            () => !IsFileBusy && !IsPriceBusy && !_isResultPageLoading && !_isLocalPricePageLoading &&
                  _activeItemSearchExpression is not null);
        StopItemSearchCommand = new RelayCommand(StopItemSearch, () => _isItemSearchActive);
        CalculatePreflightCommand = new AsyncRelayCommand(
            CalculatePreflightAsync,
            () => !IsAnyAggressivePncpMode && !IsFileBusy && !IsIndexBusy);
        StartSyncCommand = new AsyncRelayCommand(
            StartSyncAsync,
            () => !IsAnyAggressivePncpMode && !IsFileBusy && !IsIndexBusy && !IsCatalogBusy);
        PauseSyncCommand = new RelayCommand(TogglePause, () => _canPauseIndex &&
            _indexCancellation is not null && !_indexPausedForMemoryPressure);
        CancelIndexCommand = new RelayCommand(() => _indexCancellation?.Cancel(), () => _indexCancellation is not null);
        HydrateCommand = new AsyncRelayCommand(
            () => HydrateSelectedAsync(true),
            () => !IsAnyAggressivePncpMode && !IsFileBusy && !IsForegroundBusy && SelectedContract is not null);
        RetryPendingCommand = new AsyncRelayCommand(
            () => HydrateSelectedAsync(false),
            () => !IsAnyAggressivePncpMode && !IsFileBusy && !IsForegroundBusy && SelectedContract is not null);
        OpenPncpCommand = new RelayCommand<ContractRecord>(OpenContract, contract => contract is not null);
        AccessDocumentsCommand = new AsyncRelayCommand<ContractRecord>(
            AccessDocumentsAsync,
            contract => !IsAnyAggressivePncpMode && contract is not null && !IsDocumentBusy && !IsFileBusy);
        AccessItemDocumentsCommand = new AsyncRelayCommand<ItemSearchDisplayRow>(
            AccessItemDocumentsAsync,
            row => !IsAnyAggressivePncpMode && row is not null && !IsDocumentBusy && !IsFileBusy);
        ClearDocumentCacheCommand = new AsyncRelayCommand(
            ClearDocumentCacheAsync,
            () => !IsDocumentBusy && !IsFileBusy);
        CancelDocumentOperationCommand = new RelayCommand(
            () => _documentCancellation?.Cancel(),
            () => _documentCancellation is not null);
        InitializeUpdates();
        ExportBackupCommand = new AsyncRelayCommand(
            ExportBackupAsync,
            () => !IsFileBusy && !IsIndexBusy && !IsCatalogBusy && !IsPriceBusy &&
                  !IsForegroundBusy && !IsDocumentBusy && !IsPriceCacheBusy && !IsNationalPriceIndexBusy &&
                  !_automaticMaintenanceRunning && !IsAnyAggressivePncpMode);
        ImportBackupCommand = new AsyncRelayCommand(
            ImportBackupAsync,
            () => !IsFileBusy && !IsIndexBusy && !IsForegroundBusy && !IsPriceBusy &&
                  !IsCatalogBusy && !IsDocumentBusy && !IsPriceCacheBusy && !IsNationalPriceIndexBusy &&
                  !_automaticMaintenanceRunning && !IsAnyAggressivePncpMode);
        CancelFileOperationCommand = new RelayCommand(
            () => _fileOperationCancellation?.Cancel(),
            () => IsFileBusy && CanCancelFileOperation && _fileOperationCancellation is not null);
        ClearBackupRecoveriesCommand = new AsyncRelayCommand(
            ClearBackupRecoveriesAsync,
            () => !IsFileBusy);
        OpenDiagnosticLogsCommand = new AsyncRelayCommand(OpenDiagnosticLogsAsync);
        SendLastDiagnosticErrorCommand = new AsyncRelayCommand(SendLastDiagnosticErrorAsync);
        EvaluatePcCommand = new AsyncRelayCommand(EvaluatePcAsync, () => _calibrationWindow is not null || CanEvaluatePc);
        SelectResourceProfileCommand = new AsyncRelayCommand<string>(SelectResourceProfileAsync);
        ExportPerformanceReportCommand = new AsyncRelayCommand(
            ExportPerformanceReportAsync,
            () => !IsFileBusy);
        ComparePerformanceReportCommand = new AsyncRelayCommand(
            ComparePerformanceReportAsync,
            () => !IsFileBusy);
        ClearCacheCommand = new AsyncRelayCommand(
            ClearCacheAsync,
            () => !IsFileBusy && !IsForegroundBusy && !IsPriceBusy);
        ManageSweetCodesCommand = new AsyncRelayCommand(ManageSweetCodesAsync, () => !IsFileBusy);
        ToggleContractsPanelCommand = new RelayCommand(ToggleContractsPanel);
        CloseContractsPanelCommand = new RelayCommand(() => IsContractsPanelOpen = false);
        OpenSelectedContractCacheCommand = new RelayCommand(
            OpenSelectedContractCache,
            () => SelectedContract is not null);
        ToggleMaintenancePanelCommand = new RelayCommand(
            () => IsMaintenancePanelOpen = !IsMaintenancePanelOpen);
        ToggleDesktopShortcutCommand = new AsyncRelayCommand(ToggleDesktopShortcutAsync);
        CancelStartupCommand = new RelayCommand(() => _startupCancellation.Cancel());

        _maintenanceTimer = new DispatcherTimer { Interval = SyncService.AutomaticRetryDelay };
        _maintenanceTimer.Tick += OnMaintenanceTimerTick;
        _healthTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _healthTimer.Tick += async (_, _) =>
        {
            RefreshPerformanceHealth();
            await ApplyDailyRetentionAsync().ConfigureAwait(true);
        };
    }

    public RangeObservableCollection<ContractRecord> ContractResults { get; } = [];
    public RangeObservableCollection<ItemSearchDisplayRow> ItemSearchRows { get; } = [];
    public RangeObservableCollection<ItemDisplayRow> ContractItemRows { get; } = [];
    public RangeObservableCollection<CoverageDay> CoverageDays { get; } = [];
    public RangeObservableCollection<string> SweetCodeSuggestions { get; } = [];
    public IReadOnlyList<SearchGeoFilter> GeoFilters { get; }
    public IReadOnlyList<SearchSortOption> SortOptions { get; }
    public IReadOnlyList<DateRangeOption> DateRanges { get; }

    public int SelectedBasketPriceCount =>
        _retainedItemRows.Values.Count(row => row.IsSelectedForBasket);

    public bool HasSelectedBasketPrices => SelectedBasketPriceCount > 0;

    public string ManualBasketButtonText =>
        $"Criar/adicionar à cesta ({SelectedBasketPriceCount:N0})";

    public ICommand SearchCommand { get; }
    public ICommand PreviousContractPageCommand { get; }
    public ICommand NextContractPageCommand { get; }
    public ICommand CalculateExactContractCountCommand { get; }
    public ICommand CancelExactContractCountCommand { get; }
    public ICommand LoadNextItemPageCommand { get; }
    public ICommand FireBatchesCommand { get; }
    public ICommand RestartItemSearchCommand { get; }
    public ICommand ApplyPriceFilterCommand { get; }
    public ICommand StopItemSearchCommand { get; }
    public ICommand CalculatePreflightCommand { get; }
    public ICommand StartSyncCommand { get; }
    public ICommand PauseSyncCommand { get; }
    public ICommand CancelIndexCommand { get; }
    public ICommand HydrateCommand { get; }
    public ICommand RetryPendingCommand { get; }
    public ICommand OpenPncpCommand { get; }
    public ICommand AccessDocumentsCommand { get; }
    public ICommand AccessItemDocumentsCommand { get; }
    public ICommand ClearDocumentCacheCommand { get; }
    public ICommand CancelDocumentOperationCommand { get; }
    public ICommand ExportBackupCommand { get; }
    public ICommand ImportBackupCommand { get; }
    public ICommand CancelFileOperationCommand { get; }
    public ICommand ClearBackupRecoveriesCommand { get; }
    public ICommand OpenDiagnosticLogsCommand { get; }
    public ICommand SendLastDiagnosticErrorCommand { get; }
    public ICommand ExportPerformanceReportCommand { get; }
    public ICommand ComparePerformanceReportCommand { get; }
    public ICommand ClearCacheCommand { get; }
    public ICommand ManageSweetCodesCommand { get; }
    public ICommand ToggleContractsPanelCommand { get; }
    public ICommand CloseContractsPanelCommand { get; }
    public ICommand OpenSelectedContractCacheCommand { get; }
    public ICommand ToggleMaintenancePanelCommand { get; }
    public ICommand ToggleDesktopShortcutCommand { get; }
    public ICommand CancelStartupCommand { get; }

    public bool IsApplicationReady
    {
        get => _isApplicationReady;
        private set => SetProperty(ref _isApplicationReady, value);
    }

    public bool IsInitializing
    {
        get => _isInitializing;
        private set => SetProperty(ref _isInitializing, value);
    }

    public string StartupStatus
    {
        get => _startupStatus;
        private set => SetProperty(ref _startupStatus, value);
    }

    public string MaintenanceActivityText
    {
        get => _maintenanceActivityText;
        private set
        {
            if (SetProperty(ref _maintenanceActivityText, value))
            {
                OnPropertyChanged(nameof(MaintenancePanelSummary));
            }
        }
    }

    public string ResourceStatusText
    {
        get => _resourceStatusText;
        private set
        {
            if (SetProperty(ref _resourceStatusText, value))
            {
                OnPropertyChanged(nameof(MaintenancePanelSummary));
            }
        }
    }

    public string MaintenancePanelSummary => $"{MaintenanceActivityText} · {ResourceStatusText}";

    public string InterfaceIndicatorText
    {
        get => _interfaceIndicatorText;
        private set => SetProperty(ref _interfaceIndicatorText, value);
    }

    public string InterfaceIndicatorBrush
    {
        get => _interfaceIndicatorBrush;
        private set => SetProperty(ref _interfaceIndicatorBrush, value);
    }

    public string InterfaceIndicatorDetails
    {
        get => _interfaceIndicatorDetails;
        private set => SetProperty(ref _interfaceIndicatorDetails, value);
    }

    public string PncpIndicatorText
    {
        get => _pncpIndicatorText;
        private set => SetProperty(ref _pncpIndicatorText, value);
    }

    public string PncpIndicatorBrush
    {
        get => _pncpIndicatorBrush;
        private set => SetProperty(ref _pncpIndicatorBrush, value);
    }

    public string PncpIndicatorDetails
    {
        get => _pncpIndicatorDetails;
        private set => SetProperty(ref _pncpIndicatorDetails, value);
    }

    public bool IsMaintenancePanelOpen
    {
        get => _isMaintenancePanelOpen;
        set => SetProperty(ref _isMaintenancePanelOpen, value);
    }

    public bool IsDesktopShortcutEnabled
    {
        get => _isDesktopShortcutEnabled;
        private set => SetProperty(ref _isDesktopShortcutEnabled, value);
    }

    public double StartupProgress
    {
        get => _startupProgress;
        private set => SetProperty(ref _startupProgress, Math.Clamp(value, 0d, 100d));
    }

    public CancellationToken StartupCancellationToken => _startupCancellation.Token;

    public void SetStartupPhase(string phase)
    {
        StartupStatus = phase;
        StatusText = phase;
    }

    public void SetStartupProgress(DatabaseInitializationProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        StartupProgress = progress.Percentage;
        StartupStatus = $"{progress.Phase} · banco v{progress.PreviousVersion} → v{progress.TargetVersion}\n" +
                        progress.Message;
        StatusText = progress.Message;
    }

    public void CompleteStartup()
    {
        IsApplicationReady = true;
        IsInitializing = false;
        StartupProgress = 100;
        StartupStatus = "Inicialização concluída.";
        StatusText = "Pronto";
        StartPerformanceHealthMonitoring();
        NotifyCommands();
    }

    private void StartPerformanceHealthMonitoring()
    {
        RefreshPerformanceHealth();
        _healthTimer.Start();
    }

    private void RefreshPerformanceHealth()
    {
        try
        {
            var live = _performanceTelemetry.GetLiveSnapshot(PerformanceHealthEvaluator.RollingWindow);
            var recentPncp = _telemetry.GetRecentSnapshot(PerformanceHealthEvaluator.RollingWindow);
            var evaluation = PerformanceHealthEvaluator.Evaluate(live, recentPncp);
            InterfaceIndicatorText = $"Interface: {evaluation.InterfaceLabel}";
            InterfaceIndicatorBrush = IndicatorBrush(evaluation.Interface);
            PncpIndicatorText = $"PNCP: {evaluation.PncpLabel}";
            PncpIndicatorBrush = IndicatorBrush(evaluation.Pncp);
            ResourceStatusText =
                $"RAM livre: {FormatBytes(live.Resources.AvailablePhysicalMemoryBytes)} de " +
                $"{FormatBytes(live.Resources.TotalPhysicalMemoryBytes)} " +
                $"({live.Resources.MemoryLoadPercent}% em uso)";
            _aggressivePriceCacheResourcePressure = live.Resources.Pressure;
            if (IsIndexBusy && _canPauseIndex)
            {
                var lowMemory = live.Resources.Pressure == SystemResourcePressure.Critical ||
                    _indexPausedForMemoryPressure &&
                    live.Resources.AvailablePhysicalMemoryBytes < 768L * 1024 * 1024;
                if (lowMemory != _indexPausedForMemoryPressure)
                {
                    _indexPausedForMemoryPressure = lowMemory;
                    ApplyIndexPauseState();
                    if (lowMemory)
                    {
                        StatusText = "Atualização aguardando a recuperação da memória; checkpoints preservados.";
                        _diagnosticLog.Warning("manual-update", "Pausada por pressão crítica de memória.");
                    }
                    else
                    {
                        StatusText = IsIndexPaused ? "Memória recuperada; atualização ainda pausada." :
                            "Memória recuperada; atualização retomada automaticamente.";
                        _diagnosticLog.Info("manual-update", "Memória recuperada; pausa automática encerrada.");
                    }
                }
            }
            if (_manualUpdateRunning && _manualUpdateRetryAt is not null)
                OnPropertyChanged(nameof(IndexActivityText));
            if (IsAnyAggressivePncpMode &&
                live.Resources.Pressure == SystemResourcePressure.Critical)
            {
                _aggressivePriceCacheIterationCancellation?.Cancel();
                _aggressiveNationalPriceIterationCancellation?.Cancel();
            }
            InterfaceIndicatorDetails = BuildInterfaceIndicatorDetails(live, evaluation);
            PncpIndicatorDetails = BuildPncpIndicatorDetails(live, recentPncp, evaluation);
            UpdateAggressivePriceCacheActivity();
            UpdateAggressiveNationalPriceActivity();
        }
        catch (Exception exception) when (!AsyncCommandRuntime.IsCritical(exception))
        {
            InterfaceIndicatorText = "Interface: indisponível";
            InterfaceIndicatorBrush = IndicatorBrush(PerformanceIndicatorLevel.Measuring);
            PncpIndicatorText = "PNCP: indisponível";
            PncpIndicatorBrush = IndicatorBrush(PerformanceIndicatorLevel.Measuring);
            InterfaceIndicatorDetails = $"Não foi possível medir a interface: {exception.Message}";
            PncpIndicatorDetails = $"Não foi possível medir o PNCP: {exception.Message}";
        }
    }

    private static string BuildInterfaceIndicatorDetails(
        LivePerformanceSnapshot live,
        PerformanceHealthEvaluation evaluation)
    {
        var dispatcher = live.DispatcherDelaySamples == 0
            ? "Nenhum atraso ≥ 25 ms foi observado no último minuto"
            : $"Atrasos da interface: p95 {live.DispatcherDelayP95.TotalMilliseconds:N0} ms; " +
              $"máximo {live.DispatcherDelayMaximum.TotalMilliseconds:N0} ms; " +
              $"amostras {live.DispatcherDelaySamples:N0}";
        return
            $"{evaluation.InterfaceReason}\n" +
            $"{dispatcher}.\n" +
            $"RAM: {FormatBytes(live.Resources.AvailablePhysicalMemoryBytes)} livre de " +
            $"{FormatBytes(live.Resources.TotalPhysicalMemoryBytes)}; " +
            $"{live.Resources.MemoryLoadPercent}% em uso; perfil {live.Resources.Pressure}.";
    }

    private static string BuildPncpIndicatorDetails(
        LivePerformanceSnapshot live,
        PncpRecentRequestSnapshot recentPncp,
        PerformanceHealthEvaluation evaluation)
    {
        var scheduler = live.Scheduler;
        var network = scheduler is null
            ? "Fila e concorrência: aguardando medições"
            : $"Concorrência {scheduler.ActiveRequests:N0}/{scheduler.EffectiveConcurrency:N0}/" +
              $"{scheduler.MaximumConcurrency:N0} (ativas/efetiva/máxima); fila {scheduler.TotalQueued:N0}";
        var recovery = scheduler?.GrowthBlockedUntil is { } blockedUntil && blockedUntil > live.CapturedAt
            ? $"recuperação até {blockedUntil.ToLocalTime():HH:mm:ss}"
            : "sem recuperação ativa";
        var lastReduction = string.IsNullOrWhiteSpace(scheduler?.LastReductionReason)
            ? "sem motivo de recuo registrado"
            : $"último recuo: {scheduler.LastReductionReason}";
        return
            $"{evaluation.PncpReason}\n" +
            $"Último minuto: {recentPncp.Succeeded:N0} sucesso(s), " +
            $"{recentPncp.Failed:N0} falha(s) real(is), {recentPncp.Canceled:N0} cancelamento(s); " +
            $"p50 {FormatOptionalDuration(recentPncp.P50)}, " +
            $"p95 {FormatOptionalDuration(recentPncp.P95)}.\n" +
            $"{network}; {lastReduction}; {recovery}. " +
            "Cancelamentos são apenas diagnósticos e não alteram o estado do PNCP.";
    }

    private static string FormatOptionalDuration(TimeSpan? duration) =>
        duration is { } value ? $"{value.TotalSeconds:N1}s" : "aguardando";

    private static string IndicatorBrush(PerformanceIndicatorLevel level) => level switch
    {
        PerformanceIndicatorLevel.Good => "#2E7D32",
        PerformanceIndicatorLevel.Warning => "#B26A00",
        PerformanceIndicatorLevel.Critical => "#B3261E",
        _ => "#6B7280"
    };

    public string QueryText
    {
        get => _queryText;
        set
        {
            if (SetProperty(ref _queryText, value))
            {
                RefreshSweetCodeSuggestions();
            }
        }
    }

    public bool SweetCodeEnabled
    {
        get => _sweetCodeEnabled;
        set
        {
            if (SetProperty(ref _sweetCodeEnabled, value))
            {
                _ = _sweetCodeRepository.SetEnabledAsync(value);
                RefreshSweetCodeSuggestions();
            }
        }
    }

    public string? SelectedSweetCodeSuggestion
    {
        get => _selectedSweetCodeSuggestion;
        set => SetProperty(ref _selectedSweetCodeSuggestion, value);
    }

    public bool HasSweetCodeSuggestions => SweetCodeEnabled && SweetCodeSuggestions.Count > 0;

    public SearchGeoFilter SelectedGeoFilter
    {
        get => _selectedGeoFilter;
        set => SetProperty(ref _selectedGeoFilter, value);
    }

    public SearchSortOption SelectedSortOption
    {
        get => _selectedSortOption;
        set
        {
            if (!SetProperty(ref _selectedSortOption, value)) return;
            InvalidateContractResults();
            _ = EnsureContractResultsAsync();
        }
    }

    public int ItemSearchGeneration => _contractSearchGeneration;

    public DateRangeOption SelectedDateRange
    {
        get => _selectedDateRange;
        set
        {
            if (SetProperty(ref _selectedDateRange, value))
            {
                OnPropertyChanged(nameof(IsCustomDateRange));
            }
        }
    }

    public DateTime? CustomStartDate
    {
        get => _customStartDate;
        set => SetProperty(ref _customStartDate, value);
    }

    public DateTime? CustomEndDate
    {
        get => _customEndDate;
        set => SetProperty(ref _customEndDate, value);
    }

    public bool IsCustomDateRange => SelectedDateRange.IsCustom;
    public bool CanSortByNearest => true;

    public string MinimumPriceText
    {
        get => _minimumPriceText;
        set => SetProperty(ref _minimumPriceText, value);
    }

    public string MaximumPriceText
    {
        get => _maximumPriceText;
        set => SetProperty(ref _maximumPriceText, value);
    }

    public int BatchCount
    {
        get => _batchCount;
        set => SetProperty(
            ref _batchCount,
            Math.Clamp(value, 1, ItemSearchSessionService.MaximumBatchCount));
    }

    private bool HasMoreStoredPriceRows => IsCompoundSearch
        ? _localPricesNeedRefresh || _localSearchSequence!.HasMore
        : _hasMoreLocalPriceRows ||
        (_remotePriceExpansionStarted && _itemSearchService.CurrentSession is not null &&
         (!_temporaryPricePagingStarted || _hasMoreTemporaryPriceRows));

    public bool SearchUntilCandidateSetExhausted
    {
        get => _searchUntilCandidateSetExhausted;
        set => SetProperty(ref _searchUntilCandidateSetExhausted, value);
    }

    public ContractRecord? SelectedContract
    {
        get => _selectedContract;
        set
        {
            if (SetProperty(ref _selectedContract, value))
            {
                CancelSelectedContractCacheLoad(clearRows: true);
                NotifyCommands();
                if (IsContractsPanelOpen && ContractPanelViewIndex == 1)
                {
                    QueueSelectedContractCacheLoad();
                }
            }
        }
    }

    public ItemSearchDisplayRow? SelectedItemSearchRow
    {
        get => _selectedItemSearchRow;
        set
        {
            if (SetProperty(ref _selectedItemSearchRow, value))
            {
                if (value is not null)
                {
                    SelectedContract = value.Contract;
                }

                NotifyCommands();
            }
        }
    }

    public void ToggleItemPricePin(ItemSearchDisplayRow? row)
    {
        if (row is null)
        {
            return;
        }

        row.IsPinned = !row.IsPinned;
        SynchronizeRetainedItemRow(row);
        StatusText = row.IsPinned
            ? "Preço fixado; ele continuará visível ao mudar os critérios."
            : "Fixação removida.";
    }

    public void ToggleItemPriceBasketSelection(ItemSearchDisplayRow? row)
    {
        if (row is null)
        {
            return;
        }

        if (!row.IsBasketEligible)
        {
            StatusText = "Somente preços homologados ativos e positivos podem ser selecionados para a cesta.";
            return;
        }

        row.IsSelectedForBasket = !row.IsSelectedForBasket;
        SynchronizeRetainedItemRow(row);
        StatusText = row.IsSelectedForBasket
            ? $"Preço selecionado para a cesta ({SelectedBasketPriceCount:N0} marcado(s))."
            : $"Preço retirado da seleção da cesta ({SelectedBasketPriceCount:N0} marcado(s)).";
    }

    public void ClearItemPriceRetention(ItemSearchDisplayRow? row)
    {
        if (row is null)
        {
            return;
        }

        if (!row.IsPinned && !row.IsSelectedForBasket)
        {
            StatusText = "Preço já está desmarcado e sem fixação.";
            return;
        }

        row.IsPinned = false;
        row.IsSelectedForBasket = false;
        SynchronizeRetainedItemRow(row);
        StatusText = "Preço desmarcado e fixação removida.";
    }

    public IReadOnlyList<ItemSearchDisplayRow> GetSelectedBasketPrices() =>
        _retainedItemRows.Values
            .Where(row => row.IsSelectedForBasket)
            .ToArray();

    private void RefreshMarkedPriceHighlights()
    {
        var marked = GetSelectedBasketPrices();
        var decimalPlaces = SelectedQuotationProject?.Source.PriceDecimalPlaces ?? 2;
        var validity = QuotationMoney.EvaluatePriceGroup(
            marked.Select(row => row.HighlightPrice ?? 0m).ToArray(), decimalPlaces);
        for (var index = 0; index < marked.Count; index++)
            marked[index].IsValidInMarkedGroup = validity[index];
    }

    public void ApplyItemPriceAction(IReadOnlyList<ItemSearchDisplayRow> rows, ItemPriceAction action)
    {
        var toFront = new HashSet<ItemSearchDisplayRow>();
        var skipped = 0;
        foreach (var row in rows.Distinct())
        {
            if (!row.TryApplyAction(action))
            {
                skipped++;
                continue;
            }

            var key = RowKey(row);
            if (row.IsRetained)
            {
                _retainedItemRows[key] = row;
                toFront.Add(row);
            }
            else
            {
                _retainedItemRows.Remove(key);
                if (!_currentItemResultKeys.Contains(key)) _visibleItemKeys.Remove(key);
            }
        }

        // Reorder once, retaining source order within each group. The DataGrid view keeps its sort.
        var replacement = ItemSearchRows.Where(toFront.Contains)
            .Concat(ItemSearchRows.Where(row => !toFront.Contains(row) &&
                (row.IsRetained || _currentItemResultKeys.Contains(RowKey(row)))))
            .ToArray();
        if (!ItemSearchRows.SequenceEqual(replacement)) ItemSearchRows.ReplaceAll(replacement);
        RefreshMarkedPriceHighlights();
        OnPropertyChanged(nameof(SelectedBasketPriceCount));
        OnPropertyChanged(nameof(HasSelectedBasketPrices));
        OnPropertyChanged(nameof(ManualBasketButtonText));
        StatusText = $"Ação aplicada a {rows.Count - skipped:N0} preço(s)." +
            (skipped > 0 ? $" {skipped:N0} preço(s) inelegível(is) não foram marcados para a cesta." : string.Empty);
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public string DatasetSummary
    {
        get => _datasetSummary;
        private set => SetProperty(ref _datasetSummary, value);
    }

    public string CoverageSummary
    {
        get => _coverageSummary;
        private set => SetProperty(ref _coverageSummary, value);
    }

    public string PreflightSummary
    {
        get => _preflightSummary;
        private set => SetProperty(ref _preflightSummary, value);
    }

    public string ItemSummary
    {
        get => _itemSummary;
        private set => SetProperty(ref _itemSummary, value);
    }

    public string ItemSearchSummary
    {
        get => _itemSearchSummary;
        private set => SetProperty(ref _itemSearchSummary, value);
    }

    public bool IsIndexBusy
    {
        get => _isIndexBusy;
        private set
        {
            if (SetProperty(ref _isIndexBusy, value))
            {
                OnPropertyChanged(nameof(IndexActivityText));
                OnPropertyChanged(nameof(IsIndexTransferActive));
                OnPropertyChanged(nameof(IsIndexProgressIndeterminate));
                NotifyCommands();
            }
        }
    }

    public bool IsIndexPaused
    {
        get => _isIndexPaused;
        private set
        {
            if (SetProperty(ref _isIndexPaused, value))
            {
                OnPropertyChanged(nameof(IndexActivityText));
                OnPropertyChanged(nameof(IsIndexTransferActive));
                OnPropertyChanged(nameof(IsIndexProgressIndeterminate));
                OnPropertyChanged(nameof(PauseIndexButtonText));
            }
        }
    }

    public bool IsIndexTransferActive => IsIndexBusy && !IsIndexPaused;
    public bool IsIndexProgressIndeterminate => IsIndexTransferActive && !_manualUpdateRunning;
    public double ManualUpdateProgress
    {
        get => _manualUpdateProgress;
        private set => SetProperty(ref _manualUpdateProgress, Math.Clamp(value, 0d, 100d));
    }

    public string IndexActivityText => _indexUpdateStage > 0
        ? $"{(_manualUpdateRunning ? $"Ciclo {_manualUpdateCycle} — " : "")}Etapa {_indexUpdateStage}/3: " + (_indexUpdateStage switch
        {
            1 => "contratações",
            2 => "listas de itens",
            _ => "preços"
        }) + (IsIndexPaused ? " (pausada)" : " (em andamento)")
        : _manualUpdateRunning
            ? _manualUpdateRetryAt is { } retryAt
                ? $"Ciclo {_manualUpdateCycle}: próxima tentativa em " +
                  $"{FormatDuration(retryAt - DateTimeOffset.Now)} às {retryAt:HH:mm:ss}" +
                  (IsIndexPaused ? " (pausada)" : "")
                : $"Ciclo {_manualUpdateCycle}: aguardando nova tentativa" + (IsIndexPaused ? " (pausada)" : "")
        : IsIndexPaused
            ? "Índice: pausa solicitada/ativa após a etapa atual"
            : IsIndexBusy ? "Índice: consultando o PNCP" : "Atualização: inativa";

    private void SetIndexUpdateStage(int stage)
    {
        _indexUpdateStage = stage;
        OnPropertyChanged(nameof(IndexActivityText));
        OnPropertyChanged(nameof(PriceCacheActivityText));
        OnPropertyChanged(nameof(NationalPriceIndexActivityText));
    }

    private void UpdateManualUpdateProgress()
    {
        if (!_manualUpdateRunning) return;
        var coverage = CoverageDays.Count == 0 ? 0d : CoverageDays.Average(day => day.Percentage);
        var items = _lastPriceCacheProgress?.Percentage ?? 0d;
        var prices = _lastNationalPriceIndexProgress?.Percentage ?? 0d;
        // All three measures come from stored data; finalization of the global
        // update is checked separately before the bar may reach 100%.
        ManualUpdateProgress = Math.Min(99.9d, (coverage + items + prices) / 3d);
    }

    public string PauseIndexButtonText => _indexPausedForMemoryPressure ? "Aguardando RAM" :
        IsIndexPaused ? "Continuar" : "Pausar";

    public bool IsPriceBusy
    {
        get => _isPriceBusy;
        private set
        {
            if (SetProperty(ref _isPriceBusy, value))
            {
                OnPropertyChanged(nameof(PriceActivityText));
                OnPropertyChanged(nameof(IsPriceTransferActive));
                NotifyCommands();
            }
        }
    }

    public bool IsPriceTransferActive => IsPriceBusy || IsForegroundBusy;

    public string PriceActivityText => IsForegroundBusy
        ? "Preços: atualizando a contratação no PNCP"
        : IsPriceBusy
        ? _priceOperationUsesNetwork
            ? "Preços: consultando o PNCP"
            : "Preços: aplicando filtro local"
        : _isItemSearchActive
            ? "Preços: sessão pronta"
            : "Preços: inativos";

    public bool IsForegroundBusy
    {
        get => _isForegroundBusy;
        private set
        {
            if (SetProperty(ref _isForegroundBusy, value))
            {
                OnPropertyChanged(nameof(PriceActivityText));
                OnPropertyChanged(nameof(IsPriceTransferActive));
                NotifyCommands();
            }
        }
    }

    public bool IsFileBusy
    {
        get => _isFileBusy;
        private set
        {
            if (SetProperty(ref _isFileBusy, value))
            {
                NotifyCommands();
            }
        }
    }

    public double OperationProgress
    {
        get => _operationProgress;
        private set => SetProperty(ref _operationProgress, value);
    }

    public string FileOperationProgressText
    {
        get => _fileOperationProgressText;
        private set => SetProperty(ref _fileOperationProgressText, value);
    }

    public bool IsFileOperationIndeterminate
    {
        get => _isFileOperationIndeterminate;
        private set => SetProperty(ref _isFileOperationIndeterminate, value);
    }

    public bool CanCancelFileOperation
    {
        get => _canCancelFileOperation;
        private set
        {
            if (SetProperty(ref _canCancelFileOperation, value))
            {
                NotifyCommands();
            }
        }
    }

    public double PriceSearchProgress
    {
        get => _priceSearchProgress;
        private set => SetProperty(ref _priceSearchProgress, Math.Clamp(value, 0d, 100d));
    }

    public bool IsDocumentBusy
    {
        get => _isDocumentBusy;
        private set
        {
            if (SetProperty(ref _isDocumentBusy, value))
            {
                NotifyCommands();
            }
        }
    }

    public double DocumentProgress
    {
        get => _documentProgress;
        private set => SetProperty(ref _documentProgress, Math.Clamp(value, 0d, 100d));
    }

    public string DocumentProgressText
    {
        get => _documentProgressText;
        private set => SetProperty(ref _documentProgressText, value);
    }

    public int CurrentContractPage
    {
        get => _currentContractPage;
        private set
        {
            if (SetProperty(ref _currentContractPage, value))
            {
                OnPropertyChanged(nameof(ContractPageSummary));
                NotifyCommands();
            }
        }
    }

    public long ContractSearchTotal
    {
        get => _contractSearchTotal;
        private set
        {
            if (SetProperty(ref _contractSearchTotal, value))
            {
                OnPropertyChanged(nameof(ContractPageSummary));
                NotifyCommands();
            }
        }
    }

    public string ContractPageSummary => (IsCompoundSearch ? CompoundCriteriaLabel + " — " : string.Empty) + (_contractSearchCountPending
        ? $"Página {CurrentContractPage} - calculando o total exato…"
        : _contractSearchCountExact
            ? $"Página {CurrentContractPage} - {ContractSearchTotal:N0} contratação(ões)"
            : $"Página {CurrentContractPage} - pelo menos {ContractSearchTotal:N0} contratação(ões)");

    public int CurrentItemPage
    {
        get => _currentItemPage;
        private set => SetProperty(ref _currentItemPage, value);
    }

    public bool HasMoreItemCandidates
    {
        get => _hasMoreItemCandidates;
        private set
        {
            if (SetProperty(ref _hasMoreItemCandidates, value))
            {
                NotifyCommands();
            }
        }
    }

    public ResultsWorkspace SelectedResultsWorkspace
    {
        get => _selectedResultsWorkspace;
        set
        {
            if (SetProperty(ref _selectedResultsWorkspace, value) &&
                value == ResultsWorkspace.Quotations && !_quotationsInitialized)
            {
                _ = InitializeQuotationsOnDemandAsync();
            }
        }
    }

    public bool IsContractsPanelOpen
    {
        get => _isContractsPanelOpen;
        set
        {
            if (!SetProperty(ref _isContractsPanelOpen, value))
            {
                return;
            }

            if (!value)
            {
                CancelSelectedContractCacheLoad(clearRows: false);
            }
            else if (ContractPanelViewIndex == 1)
            {
                QueueSelectedContractCacheLoad();
            }
            else
            {
                _ = EnsureContractResultsAsync();
            }
        }
    }

    public int ContractPanelViewIndex
    {
        get => _contractPanelViewIndex;
        set
        {
            if (!SetProperty(ref _contractPanelViewIndex, Math.Clamp(value, 0, 1)))
            {
                return;
            }

            if (_contractPanelViewIndex == 1 && IsContractsPanelOpen)
            {
                QueueSelectedContractCacheLoad();
            }
            else
            {
                CancelSelectedContractCacheLoad(clearRows: false);
                _ = EnsureContractResultsAsync();
            }
        }
    }

    public string DataFolder => _dataFolder;

    public PreflightEstimate? Preflight
    {
        get => _preflight;
        private set => SetProperty(ref _preflight, value);
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await ApplyLocalRetentionAsync(compact: false, cancellationToken).ConfigureAwait(true);
        await LoadSweetCodesAsync().ConfigureAwait(true);
    }

    public async Task InitializeDeferredAsync(CancellationToken cancellationToken = default)
    {
        using var span = _performanceTelemetry.Begin("startup", "deferred-initialization");
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await SearchAsync(resetSession: false).ConfigureAwait(true);
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            await RefreshDatasetSummaryAsync().ConfigureAwait(true);
            await RefreshCoverageAsync().ConfigureAwait(true);
            await RefreshPriceCacheProgressAsync().ConfigureAwait(true);
            await RefreshNationalPriceIndexProgressAsync().ConfigureAwait(true);
            await RefreshCatalogCoverageAsync().ConfigureAwait(true);
            span.Complete();
        }
        catch (OperationCanceledException exception)
        {
            span.Fail(exception);
            throw;
        }
        catch (Exception exception)
        {
            span.Fail(exception);
            _diagnosticLog.Warning("startup", $"Carga secundária adiada: {exception.Message}");
        }
    }

    public void StartBackgroundMaintenance()
    {
        if (_disposed)
        {
            return;
        }

        _maintenanceCoordinator.NotifyVisibleActivity();
        _ = RunAutomaticMaintenanceCycleAsync();
    }

    public void NotifyMaintenancePausedForVisibleActivity()
    {
        if (!_disposed)
        {
            MaintenanceActivityText =
                "Manutenção: pausada para priorizar sua atividade; retomada após 30 s";
        }
    }

    private async Task InitializeQuotationsOnDemandAsync()
    {
        if (_quotationsInitialized || _disposed)
        {
            return;
        }

        _quotationsInitialized = true;
        try
        {
            await _quotationService.RecoverInterruptedAutomationAsync().ConfigureAwait(true);
            await RefreshQuotationProjectsAsync().ConfigureAwait(true);
        }
        catch (Exception exception)
        {
            _quotationsInitialized = false;
            _diagnosticLog.Warning("quotations", $"Carga sob demanda adiada: {exception.Message}");
        }
    }

    public async Task ShutdownAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _startupCancellation.Cancel();
        if (_calibrationTask is { } calibrationTask)
        {
            try { await calibrationTask.ConfigureAwait(true); }
            catch (Exception exception) when (!AsyncCommandRuntime.IsCritical(exception)) { }
        }
        _visibleIdleResumeCancellation?.Cancel();
        _maintenanceTimer.Stop();
        _healthTimer.Stop();
        _indexCancellation?.Cancel();
        _contractSearchCancellation?.Cancel();
        _contractCountCancellation?.Cancel();
        _selectedContractCacheCancellation?.Cancel();
        _priceCancellation?.Cancel();
        _foregroundCancellation?.Cancel();
        _documentCancellation?.Cancel();
        _fileOperationCancellation?.Cancel();
        if (_gitHubUpdateTask is { } updateTask)
        {
            try { await updateTask.ConfigureAwait(true); }
            catch (Exception exception) when (!AsyncCommandRuntime.IsCritical(exception)) { }
        }
        _catalogCancellation?.Cancel();
        _isAggressivePriceCacheMode = false;
        _aggressivePriceCacheIterationCancellation?.Cancel();
        _priceCacheCycleCancellation?.Cancel();
        _isAggressiveNationalPriceMode = false;
        _aggressiveNationalPriceIterationCancellation?.Cancel();
        _nationalPriceCycleCancellation?.Cancel();
        _quotationAutomationCancellation?.Cancel();
        _backgroundCacheSuppression?.Dispose();
        _backgroundCacheSuppression = null;
        await _columnLayouts.FlushAsync().ConfigureAwait(true);
        if (_quotationAutomationCompletion is { } quotationCompletion)
        {
            await quotationCompletion.Task.ConfigureAwait(true);
        }

        if (_priceCacheCycleTask is { } priceCacheTask)
        {
            try
            {
                await priceCacheTask.ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                // Normal application shutdown.
            }
        }

        if (_nationalPriceCycleTask is { } nationalPriceTask)
        {
            try
            {
                await nationalPriceTask.ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                // Normal application shutdown.
            }
        }

        SetItemSearchActive(false);
        await _itemSearchService.DisposeAsync().ConfigureAwait(false);
        await _transientItemSearchService.DisposeAsync().ConfigureAwait(false);
        _documentResources.Dispose();
        _itemResultBuffer.Dispose();
        _visibleIdleResumeCancellation?.Dispose();
        _selectedContractCacheCancellation?.Dispose();
        _startupCancellation.Dispose();
    }

    public ValueTask DisposeAsync() => new(ShutdownAsync());

    public void ApplySelectedSweetCode()
    {
        if (SelectedSweetCodeSuggestion is not { Length: > 0 } suggestion)
        {
            return;
        }

        QueryText = suggestion;
        SweetCodeSuggestions.Clear();
        SelectedSweetCodeSuggestion = null;
        OnPropertyChanged(nameof(HasSweetCodeSuggestions));
    }

    public void DismissSweetCodeSuggestions()
    {
        SweetCodeSuggestions.Clear();
        SelectedSweetCodeSuggestion = null;
        OnPropertyChanged(nameof(HasSweetCodeSuggestions));
    }

    private async Task LoadSweetCodesAsync()
    {
        _sweetCodeLibrary = await _sweetCodeRepository.LoadAsync().ConfigureAwait(true);
        _sweetCodeEnabled = _sweetCodeLibrary.Enabled;
        OnPropertyChanged(nameof(SweetCodeEnabled));
        RefreshSweetCodeSuggestions();
    }

    private async Task ManageSweetCodesAsync()
    {
        var window = new Views.SweetCodeWindow(_sweetCodeLibrary.Enabled, _sweetCodeLibrary.Expressions)
        {
            Owner = Application.Current.MainWindow
        };
        if (window.ShowDialog() != true)
        {
            return;
        }

        IsFileBusy = true;
        try
        {
            await _sweetCodeRepository.SaveAsync(window.SweetCodesEnabled, window.Expressions).ConfigureAwait(true);
            _sweetCodeLibrary = new SweetCodeLibrary(window.SweetCodesEnabled, window.Expressions);
            _sweetCodeEnabled = window.SweetCodesEnabled;
            OnPropertyChanged(nameof(SweetCodeEnabled));
            RefreshSweetCodeSuggestions();
            StatusText = $"Sweet Code atualizado: {window.Expressions.Count:N0} expressão(ões).";
        }
        finally
        {
            IsFileBusy = false;
        }
    }

    private void RefreshSweetCodeSuggestions()
    {
        SweetCodeSuggestions.Clear();
        SelectedSweetCodeSuggestion = null;
        if (!SweetCodeEnabled)
        {
            OnPropertyChanged(nameof(HasSweetCodeSuggestions));
            return;
        }

        var prefix = SearchText.Normalize(QueryText);
        if (prefix.Length == 0)
        {
            OnPropertyChanged(nameof(HasSweetCodeSuggestions));
            return;
        }

        foreach (var expression in _sweetCodeLibrary.Expressions
                     .Where(expression => SearchText.Normalize(expression)
                         .StartsWith(prefix, StringComparison.Ordinal))
                     .Take(12))
        {
            SweetCodeSuggestions.Add(expression);
        }

        SelectedSweetCodeSuggestion = SweetCodeSuggestions.FirstOrDefault();
        OnPropertyChanged(nameof(HasSweetCodeSuggestions));
    }

    private async Task SearchAsync(
        bool resetSession,
        bool restartPriceSession = false,
        bool revalidateStalePrices = false,
        bool loadAllLocalPrices = true,
        bool userSearch = false)
    {
        IReadOnlyList<SearchExpression> criteria;
        try
        {
            // Validate before cancelling work or replacing any visible results.
            criteria = SearchText.ParseMainCriteria(QueryText);
        }
        catch (SearchQueryException exception)
        {
            StatusText = $"Pesquisa rejeitada: {exception.Message}";
            return;
        }
        _calibrationCancellation?.Cancel();
        if (IsAnyAggressivePncpMode)
        {
            StatusText = "Desative o download agressivo antes de pesquisar no PNCP.";
            return;
        }

        CancellationTokenSource? priceCancellation = null;
        if (resetSession)
        {
            CloseMainSearchReport("Outra execução iniciou antes do fim do recorte.");
            Interlocked.Increment(ref _priceRunGeneration);
            var previousPriceCancellation = _priceCancellation;
            priceCancellation = new CancellationTokenSource();
            _priceCancellation = priceCancellation;
            previousPriceCancellation?.Cancel();
            _itemSearchService.Stop();
            previousPriceCancellation?.Dispose();
            _isStalePriceRevalidationActive = false;
            SetPriceBusy(false, usesNetwork: false);
            _restartPriceSessionOnNextExpansion = restartPriceSession;
        }

        using var visibleActivity = _requestScheduler.SuppressBackgroundRequests();
        _visibleIdleResumeCancellation?.Cancel();
        _visibleIdleResumeCancellation?.Dispose();
        _visibleIdleResumeCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            _startupCancellation.Token);
        var visibleIdleToken = _visibleIdleResumeCancellation.Token;
        _priceCacheService.PauseForVisibleActivity();
        if (IsIndexBusy && !_indexPausedByUser)
        {
            _indexPausedForVisibleActivity = true;
            ApplyIndexPauseState();
        }

        if (IsCatalogBusy && !IsCatalogPaused)
        {
            _catalogSyncService.Pause();
            IsCatalogPaused = true;
            _catalogPausedForVisibleActivity = true;
        }

        _contractSearchCancellation?.Cancel();
        _contractSearchCancellation?.Dispose();
        _contractCountCancellation?.Cancel();
        _contractCountCancellation?.Dispose();
        _contractCountCancellation = null;
        _contractSearchCountPending = false;
        _contractSearchCountExact = false;
        _contractPageHasMore = false;
        ContractSearchTotal = 0;
        _contractSearchCancellation = new CancellationTokenSource();
        var searchGeneration = Interlocked.Increment(ref _contractSearchGeneration);
        _isLocalPricePageLoading = false;
        InvalidateContractResults();
        OnPropertyChanged(nameof(ItemSearchGeneration));
        try
        {
            var (startDate, endDate) = ResolveDateRange();
            var sort = SelectedSortOption.Value;
            var activeSearchQuery = new SearchQuery(
                criteria[0].OriginalText,
                SelectedGeoFilter,
                startDate,
                endDate,
                sort,
                1,
                ContractPageSize);
            if (resetSession)
            {
                _localSearchSequence = criteria.Count > 1
                    ? new MainSearchLocalSequence(_priceCacheRepository, activeSearchQuery, criteria)
                    : null;
                _activeCompoundPart = 0;
                OnPropertyChanged(nameof(IsCompoundSearch));
                OnPropertyChanged(nameof(MainSearchApiHint));
            }
            else if (_localSearchSequence is { } sequence)
            {
                activeSearchQuery = sequence.Queries[_activeCompoundPart];
            }
            _activeSearchQuery = activeSearchQuery;
            if (!resetSession || string.IsNullOrWhiteSpace(activeSearchQuery.Text))
            {
                await EnsureContractResultsAsync().ConfigureAwait(true);
                if (searchGeneration != Volatile.Read(ref _contractSearchGeneration))
                {
                    return;
                }

                if (string.IsNullOrWhiteSpace(activeSearchQuery.Text))
                {
                    StopItemSearch();
                    ResetCurrentItemRows();
                    CurrentItemPage = 0;
                    HasMoreItemCandidates = false;
                    ItemSearchSummary = "Pesquisa vazia: nenhuma chamada de itens ou preços foi iniciada.";
                    SelectedResultsWorkspace = ResultsWorkspace.Search;
                    IsContractsPanelOpen = false;
                }

                return;
            }

            if (userSearch && _trackMainSearch) BeginMainSearchReport(activeSearchQuery, criteria);
            var activePriceCancellation = priceCancellation ??
                throw new InvalidOperationException("A pesquisa de itens não possui token de cancelamento.");
            SetItemSearchActive(false);
            await RemoveInvalidRetainedPricesAsync(activePriceCancellation.Token).ConfigureAwait(true);
            if (searchGeneration != Volatile.Read(ref _contractSearchGeneration)) return;
            ResetCurrentItemRows();
            CurrentItemPage = 0;
            HasMoreItemCandidates = true;
            SelectedItemSearchRow = null;
            SelectedResultsWorkspace = ResultsWorkspace.Search;
            _searchTelemetryBaseline = _telemetry.GetSnapshot();
            PriceSearchProgress = 0;
            _activeItemSearchExpression = criteria[0];
            _localPricePage = 0;
            _localPriceCursor = null;
            _localPricesNeedRefresh = false;
            _hasMoreLocalPriceRows = false;
            _localPriceRowsLoaded = 0;
            _temporaryPriceCursor = null;
            _temporaryPricePagingStarted = false;
            _hasMoreTemporaryPriceRows = false;
            _temporaryPriceRowsLoaded = 0;
            _remotePriceExpansionStarted = false;
            _localItemSearchSummary = null;
            ItemSearchSummary = "Buscando a primeira página no cache local…";
            SetItemSearchActive(true);
            var localRows = await LoadLocalPricePageAsync(activePriceCancellation.Token).ConfigureAwait(true);
            if (searchGeneration != Volatile.Read(ref _contractSearchGeneration))
            {
                return;
            }

            CurrentItemPage = _localSearchSequence?.ActionsStarted ?? (localRows > 0 ? 1 : 0);
            NotifyCommands();
            HasMoreItemCandidates = _hasMoreLocalPriceRows;
            ItemSearchSummary = IsCompoundSearch ? BuildCompoundSummary(localRows) : $"{localRows:N0} preços locais atuais exibidos.";
            StatusText = ItemSearchSummary;
            await EnsureContractResultsAsync().ConfigureAwait(true);
            if (searchGeneration != Volatile.Read(ref _contractSearchGeneration))
            {
                return;
            }

            if (loadAllLocalPrices && LoadAllPrices && HasMoreStoredPriceRows)
            {
                activePriceCancellation.Token.ThrowIfCancellationRequested();
                await LoadNextItemPageAsync().ConfigureAwait(true);
                if (searchGeneration != Volatile.Read(ref _contractSearchGeneration)) return;
            }

            if (revalidateStalePrices && !IsCompoundSearch)
            {
                await RevalidateStalePricesAsync(
                        activeSearchQuery,
                        _activeItemSearchExpression,
                        searchGeneration,
                        activePriceCancellation.Token)
                    .ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException)
        {
            if (searchGeneration == Volatile.Read(ref _contractSearchGeneration))
                StatusText = "Pesquisa interrompida; os preços encontrados foram preservados.";
        }
        catch (Exception exception)
        {
            if (searchGeneration == Volatile.Read(ref _contractSearchGeneration))
            {
                StatusText = $"Não foi possível pesquisar: {exception.Message}";
                ItemSearchSummary = $"Pesquisa rejeitada: {exception.Message}";
            }
        }
        finally
        {
            _ = ResumeVisiblePausedWorkAfterIdleAsync(
                _indexPausedForVisibleActivity,
                _catalogPausedForVisibleActivity,
                resumePriceCache: true,
                cancellationToken: visibleIdleToken);
        }
    }

    private async Task ResumeVisiblePausedWorkAfterIdleAsync(
        bool resumeIndex,
        bool resumeCatalog,
        bool resumePriceCache,
        CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(
                    AdaptiveMaintenanceCoordinator.VisibleIdleDelay,
                    cancellationToken)
                .ConfigureAwait(true);
            if (resumeIndex && IsIndexBusy && _indexPausedForVisibleActivity)
            {
                _indexPausedForVisibleActivity = false;
                ApplyIndexPauseState();
            }

            if (resumeCatalog && IsCatalogBusy && IsCatalogPaused)
            {
                _catalogSyncService.Resume();
                IsCatalogPaused = false;
                _catalogPausedForVisibleActivity = false;
            }

            if (resumePriceCache)
            {
                _priceCacheService.ResumeAfterVisibleActivity();
            }
        }
        catch (OperationCanceledException)
        {
            // Encerramento durante a janela de ociosidade.
        }
    }

    private void InvalidateContractResults(bool clearRows = true)
    {
        _contractResultsGeneration++;
        _contractResultsLoaded = false;
        _contractPageHasMore = false;
        _contractCountCancellation?.Cancel();
        _contractSearchCountPending = false;
        _contractSearchCountExact = false;
        ContractSearchTotal = 0;
        CurrentContractPage = 1;
        if (clearRows) ContractResults.Clear();
        OnPropertyChanged(nameof(ContractPageSummary));
        NotifyCommands();
    }

    private async Task EnsureContractResultsAsync()
    {
        if (!IsContractsPanelOpen || ContractPanelViewIndex != 0 || _activeSearchQuery is null ||
            _contractResultsLoaded || _loadingContractResultsGeneration == _contractResultsGeneration) return;
        var generation = _contractResultsGeneration;
        _loadingContractResultsGeneration = generation;
        try
        {
            await LoadContractPageAsync(1, cancellationToken: _contractSearchCancellation?.Token ?? _startupCancellation.Token)
                .ConfigureAwait(true);
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            if (generation == _contractResultsGeneration)
                StatusText = $"Não foi possível carregar as contratações: {exception.Message}";
        }
        finally
        {
            if (_loadingContractResultsGeneration == generation) _loadingContractResultsGeneration = -1;
        }
    }

    private async Task LoadContractPageAsync(
        int page,
        int? expectedGeneration = null,
        CancellationToken cancellationToken = default)
    {
        if (_activeSearchQuery is null)
        {
            var (startDate, endDate) = ResolveDateRange();
            _activeSearchQuery = new SearchQuery(
                QueryText.Trim(),
                SelectedGeoFilter,
                startDate,
                endDate,
                SelectedSortOption.Value,
                1,
                ContractPageSize);
        }

        StatusText = "Pesquisando no índice local…";
        var generation = expectedGeneration ?? Volatile.Read(ref _contractSearchGeneration);
        var resultsGeneration = _contractResultsGeneration;
        var query = _activeSearchQuery with
        {
            Page = Math.Max(1, page),
            PageSize = ContractPageSize,
            Sort = SelectedSortOption.Value
        };
        var result = await Task.Run(
                () => _repository.SearchPageAsync(query, cancellationToken),
                cancellationToken)
            .ConfigureAwait(true);
        if (generation != Volatile.Read(ref _contractSearchGeneration) || resultsGeneration != _contractResultsGeneration)
        {
            return;
        }

        using var applySpan = _performanceTelemetry.Begin("ui", "contract-results-apply");
        var selectedContractId = SelectedContract?.PncpId;
        ContractResults.ReplaceAll(result.Results);
        SelectedContract = result.Results.FirstOrDefault(contract => contract.PncpId == selectedContractId);
        _contractResultsLoaded = true;
        CurrentContractPage = result.Page;
        _contractPageHasMore = result.MayHaveMore;
        var observedTotal = Math.Max(
            result.Results.Count,
            (result.Page - 1L) * result.PageSize + result.Results.Count +
            (result.MayHaveMore ? 1 : 0));
        if (!_contractSearchCountExact)
        {
            ContractSearchTotal = Math.Max(ContractSearchTotal, observedTotal);
            if (!result.MayHaveMore)
            {
                _contractSearchCountExact = true;
                ContractSearchTotal = (result.Page - 1L) * result.PageSize + result.Results.Count;
            }
        }
        OnPropertyChanged(nameof(ContractPageSummary));
        StatusText = _contractSearchCountExact
            ? $"Índice local: {ContractSearchTotal:N0} contratação(ões)."
            : $"Índice local: {result.Results.Count:N0} linha(s) exibida(s); total exato sob demanda.";
        NotifyCommands();
        applySpan.Complete(result.Results.Count);
    }

    private async Task CalculateExactContractCountAsync()
    {
        var query = _activeSearchQuery;
        var searchCancellation = _contractSearchCancellation;
        if (query is null || searchCancellation is null)
        {
            return;
        }

        _contractCountCancellation?.Cancel();
        _contractCountCancellation?.Dispose();
        _contractCountCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            searchCancellation.Token,
            _startupCancellation.Token);
        _contractSearchCountPending = true;
        OnPropertyChanged(nameof(ContractPageSummary));
        NotifyCommands();
        await CompleteContractCountAsync(
                query,
                Volatile.Read(ref _contractSearchGeneration),
                _contractCountCancellation.Token)
            .ConfigureAwait(true);
    }

    private async Task CompleteContractCountAsync(
        SearchQuery query,
        int generation,
        CancellationToken cancellationToken)
    {
        try
        {
            var total = await Task.Run(
                    () => _repository.CountSearchAsync(query, cancellationToken),
                    cancellationToken)
                .ConfigureAwait(true);
            if (generation != Volatile.Read(ref _contractSearchGeneration))
            {
                return;
            }

            ContractSearchTotal = total;
            _contractSearchCountPending = false;
            _contractSearchCountExact = true;
            OnPropertyChanged(nameof(ContractPageSummary));
            StatusText = $"Índice local: {total:N0} contratação(ões).";
        }
        catch (OperationCanceledException)
        {
            if (generation == Volatile.Read(ref _contractSearchGeneration))
            {
                _contractSearchCountPending = false;
                OnPropertyChanged(nameof(ContractPageSummary));
            }
        }
        catch (Exception exception)
        {
            if (generation == Volatile.Read(ref _contractSearchGeneration))
            {
                _contractSearchCountPending = false;
                OnPropertyChanged(nameof(ContractPageSummary));
                _diagnosticLog.Warning("performance", $"Contagem exata adiada: {exception.Message}");
            }
        }
        finally
        {
            NotifyCommands();
        }
    }

    private async Task RefreshLocalItemSearchSummaryAsync(
        SearchQuery query,
        SearchExpression expression,
        int generation,
        CancellationToken cancellationToken)
    {
        try
        {
            var summary = await Task.Run(
                    () => _repository.GetItemSearchLocalSummaryAsync(query, expression, cancellationToken),
                    cancellationToken)
                .ConfigureAwait(true);
            if (generation == Volatile.Read(ref _contractSearchGeneration))
            {
                _localItemSearchSummary = summary;
                if (!_remotePriceExpansionStarted)
                {
                    ItemSearchSummary = BuildLocalSearchSummary();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // A newer search superseded this summary.
        }
        catch (Exception exception)
        {
            _diagnosticLog.Warning("performance", $"Resumo local adiado: {exception.Message}");
        }
    }

    private async Task RevalidateStalePricesAsync(
        SearchQuery query,
        SearchExpression expression,
        int searchGeneration,
        CancellationToken cancellationToken)
    {
        using var span = _performanceTelemetry.Begin("price-search", "stale-revalidation");
        _isStalePriceRevalidationActive = true;
        SetPriceBusy(true, usesNetwork: true);
        try
        {
            var progress = new Progress<StalePriceRevalidationProgress>(value =>
            {
                if (searchGeneration != Volatile.Read(ref _contractSearchGeneration))
                {
                    return;
                }

                PriceSearchProgress = value.Percentage;
                ItemSearchSummary = value.TotalContracts == 0
                    ? $"{_localPriceRowsLoaded:N0} preços locais atuais exibidos; nenhum preço alterado aguarda revalidação."
                    : $"Revalidando {value.TotalContracts:N0} contratações alteradas no PNCP… " +
                      $"{value.ProcessedContracts:N0}/{value.TotalContracts:N0} concluída(s); " +
                      $"chamadas de resultados: {value.ItemResultCalls:N0}; falhas: {value.FailedCalls:N0}.";
                StatusText = value.TotalContracts == 0
                    ? "Resultados locais atuais entregues."
                    : $"Revalidando preços alterados no PNCP: {value.ProcessedContracts:N0}/" +
                      $"{value.TotalContracts:N0} contratação(ões).";
            });
            var result = await _itemSearchService.RevalidateStaleMatchesAsync(
                    query,
                    expression,
                    progress,
                    cancellationToken)
                .ConfigureAwait(true);
            if (searchGeneration != Volatile.Read(ref _contractSearchGeneration))
            {
                return;
            }

            if (result.TotalContracts == 0)
            {
                PriceSearchProgress = 100;
                ItemSearchSummary =
                    $"{_localPriceRowsLoaded:N0} preços locais atuais exibidos; " +
                    "nenhum preço alterado aguarda revalidação.";
                StatusText = "Resultados locais atuais entregues.";
                span.Complete();
                return;
            }

            await ReloadLocalPricesAtomicallyAsync(cancellationToken).ConfigureAwait(true);
            PriceSearchProgress = 100;
            ItemSearchSummary =
                $"Revalidação concluída; resultados locais atualizados. " +
                $"{result.ProcessedContracts:N0} contratação(ões) examinada(s), " +
                $"{result.ItemResultCalls:N0} resultado(s) consultado(s) e " +
                $"{result.FailedCalls:N0} falha(s).";
            StatusText = "Revalidação concluída; resultados locais atualizados.";
            span.Complete(result.ProcessedContracts);
        }
        catch (OperationCanceledException)
        {
            if (searchGeneration == Volatile.Read(ref _contractSearchGeneration))
            {
                ItemSearchSummary =
                    $"Revalidação interrompida; {_localPriceRowsLoaded:N0} preços locais atuais permanecem exibidos.";
                StatusText = "Revalidação de preços interrompida; checkpoints preservados.";
            }
            span.Complete();
        }
        catch (Exception exception)
        {
            if (searchGeneration == Volatile.Read(ref _contractSearchGeneration))
            {
                ItemSearchSummary =
                    $"Os preços locais atuais permanecem exibidos. Falha ao revalidar alterações: {exception.Message}";
                StatusText = "Revalidação adiada; será tentada novamente em uma nova pesquisa.";
            }
            span.Fail(exception);
        }
        finally
        {
            if (searchGeneration == Volatile.Read(ref _contractSearchGeneration))
            {
                _isStalePriceRevalidationActive = false;
                SetPriceBusy(false, usesNetwork: false);
                NotifyCommands();
            }
        }
    }

    private async Task ChangeContractPageAsync(int page)
    {
        try
        {
            await LoadContractPageAsync(page).ConfigureAwait(true);
        }
        catch (Exception exception)
        {
            StatusText = $"Não foi possível mudar a página: {exception.Message}";
        }
    }

    private async Task RestartItemSearchAsync()
    {
        if (IsCompoundSearch)
        {
            await SearchAsync(resetSession: true, userSearch: true).ConfigureAwait(true);
            return;
        }
        if (MessageBox.Show(
                "Reiniciar esta pesquisa cria uma nova rotação e descarta apenas o progresso " +
                "retomável da pesquisa geral atual. O cache permanente não será alterado. Continuar?",
                "Reiniciar pesquisa",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        await SearchAsync(resetSession: true, restartPriceSession: true, userSearch: true).ConfigureAwait(true);
    }

    private async Task LoadNextItemPageAsync()
    {
        if (_disposed || _isResultPageLoading || _isLocalPricePageLoading)
        {
            return;
        }

        if (!HasMoreStoredPriceRows)
        {
            return;
        }

        _isResultPageLoading = true;
        if (_priceCancellation is null || _priceCancellation.IsCancellationRequested)
        {
            _priceCancellation?.Dispose();
            _priceCancellation = new CancellationTokenSource();
        }
        SetItemSearchActive(true);
        NotifyCommands();
        try
        {
            ItemSearchSummary = "Carregando mais preços salvos; pesquisa local em andamento…";
            var cancellationToken = _priceCancellation?.Token ?? _startupCancellation.Token;
            if (_localPricesNeedRefresh)
            {
                await RemoveInvalidRetainedPricesAsync(cancellationToken).ConfigureAwait(true);
                await ReloadLocalPricesAtomicallyAsync(cancellationToken).ConfigureAwait(true);
                if (_localPricesNeedRefresh) return;
            }
            await LoadStoredPricePagesAsync(cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            ItemSearchSummary =
                "Carregamento interrompido; as linhas e o cursor do último bloco concluído foram preservados.";
            StatusText = ItemSearchSummary;
        }
        finally
        {
            _isResultPageLoading = false;
            NotifyCommands();
        }
    }

    private async Task FireBatchesAsync()
    {
        if (IsCompoundSearch) return;
        var cancellation = _priceCancellation;
        if (cancellation is null || cancellation.IsCancellationRequested)
        {
            ItemSearchSummary = "Execute novamente a mesma pesquisa para retomar a sessão de preços.";
            return;
        }

        var query = _activeSearchQuery;
        var expression = _activeItemSearchExpression;
        if (query is null || expression is null)
        {
            ItemSearchSummary = "Pesquise um item antes de ampliar pela API.";
            return;
        }

        var exhaustCandidateSet = SearchUntilCandidateSetExhausted;
        if (exhaustCandidateSet)
        {
            ItemSearchSummary = "Calculando o total de contratações candidatas para esgotar pela API…";
            await RefreshLocalItemSearchSummaryAsync(
                    query,
                    expression,
                    Volatile.Read(ref _contractSearchGeneration),
                    cancellation.Token)
                .ConfigureAwait(true);
            if (!ConfirmExhaustiveItemSearch())
            {
                ItemSearchSummary =
                    $"{_localPriceRowsLoaded:N0} preços locais atuais preservados; " +
                    "a ampliação pela API não foi iniciada.";
                return;
            }
        }

        if (!_remotePriceExpansionStarted)
        {
            ItemSearchSummary = "Preparando a sessão explícita de ampliação pela API…";
            await _itemSearchService.StartAsync(
                    query with { Page = 1, PageSize = 200 },
                    _restartPriceSessionOnNextExpansion,
                    cancellation.Token)
                .ConfigureAwait(true);
            _restartPriceSessionOnNextExpansion = false;
            _remotePriceExpansionStarted = true;
            HasMoreItemCandidates = true;
        }

        await RunSelectedBatchesAsync(
                cancellation.Token,
                exhaustCandidateSet: exhaustCandidateSet)
            .ConfigureAwait(true);
    }

    private async Task RunSelectedBatchesAsync(
        CancellationToken cancellationToken,
        int? exactContractCount = null,
        bool exhaustCandidateSet = false)
    {
        if (IsAnyAggressivePncpMode)
        {
            ItemSearchSummary = "Desative o download agressivo antes de consultar preços no PNCP.";
            return;
        }

        using var expansionSpan = _performanceTelemetry.Begin("price-search", "explicit-api-expansion");
        var effectiveBatchCount = BatchCount;
        var estimatedCandidateContracts = _localItemSearchSummary?.CandidateContracts;
        var exhaustiveProgressCount = estimatedCandidateContracts is > 0
            ? checked((int)Math.Min(int.MaxValue, estimatedCandidateContracts.Value))
            : (int?)null;
        var requestedContracts = exhaustCandidateSet
            ? exhaustiveProgressCount ?? ItemSearchDefaults.ContractsPerBatch
            : exactContractCount is > 0
            ? exactContractCount.Value
            : checked(effectiveBatchCount * ItemSearchDefaults.ContractsPerBatch);
        var largeConfirmed = exhaustCandidateSet || requestedContracts <= 500;
        if (!largeConfirmed)
        {
            var answer = MessageBox.Show(
                $"Examinar as próximas {requestedContracts:N0} contratações " +
                $"({effectiveBatchCount:N0} lote(s) de 50)?\n\n" +
                "Todos os itens compatíveis encontrados serão consultados. Por isso, a quantidade de " +
                "chamadas de preço pode ser maior que o número de contratações.",
                "Confirmar lotes de preços",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes)
            {
                return;
            }

            largeConfirmed = true;
        }

        SetPriceBusy(true, usesNetwork: true);
        var runGeneration = Interlocked.Increment(ref _priceRunGeneration);
        _activeExpansionExhaustive = exhaustCandidateSet;
        _activeExpansionRemaining = exhaustCandidateSet ? 0 : requestedContracts;
        try
        {
            _remotePriceExpansionStarted = true;
            PriceSearchProgress = 0;
            var (minimum, maximum) = ParsePriceRange();
            using var requestScope = PncpRequestOptions.BeginScope(PncpRequestPriority.AdditionalBatches);
            var progress = new Progress<PriceBatchProgress>(value =>
                UpdateItemSearchProgress(value, runGeneration));
            var streamedRows = 0;
            var rowProgress = new Progress<IReadOnlyList<ItemSearchRow>>(rows =>
            {
                if (runGeneration != Volatile.Read(ref _priceRunGeneration))
                {
                    return;
                }

                streamedRows += AppendUniqueRows(rows);
                ItemSearchSummary =
                    $"{streamedRows:N0} preço(s) novo(s) recebido(s) durante os lotes da API; continuando…";
            });
            var result = await _itemSearchService.RunContinuousAsync(
                new PriceBatchRequest(
                    effectiveBatchCount,
                    largeConfirmed,
                    exhaustCandidateSet
                        ? PriceBatchBudgetMode.CandidateContracts
                        : PriceBatchBudgetMode.UnresolvedContracts,
                    exhaustCandidateSet ? exhaustiveProgressCount : exactContractCount)
                {
                    ExhaustCandidateSet = exhaustCandidateSet
                },
                minimum,
                maximum,
                progress,
                rowProgress,
                cancellationToken: cancellationToken).ConfigureAwait(true);
            await _itemResultBuffer.FlushAsync().ConfigureAwait(true);
            HasMoreItemCandidates = !result.CandidateSetExhausted;
            PriceSearchProgress = 100;
            if (runGeneration == Volatile.Read(ref _priceRunGeneration))
            {
                _activeExpansionRemaining = 0;
                _activeExpansionExhaustive = false;
                _hasMoreTemporaryPriceRows =
                    result.AvailableSessionRows > _temporaryPriceRowsLoaded;
                NotifyCommands();
            }
            ItemSearchSummary =
                $"{BuildLocalSearchSummary()} {result.Message} Etapa {result.GeographicStage}; " +
                $"{result.ContractsScanned:N0} contratação(ões) examinada(s) na sessão; " +
                $"{result.ExpandedContracts:N0} ampliada(s) pela API; " +
                $"{result.FullyResolvedContracts:N0} resolvida(s) pelo cache; " +
                $"{BuildRemainingCandidates(result.ContractsScanned)}; " +
                $"{result.MatchedItems:N0} item(ns) compatível(is); " +
                $"{result.RevealedPrices:N0} preço(s) homologado(s) revelado(s); " +
                $"chamadas de listas/resultados: {result.ItemListCalls:N0}/{result.ItemResultCalls:N0}; " +
                $"falhas na sessão: {result.TotalFailedCalls:N0}. " +
                BuildSearchTrafficSummary();
            expansionSpan.Complete(result.ProcessedContracts);
        }
        catch (OperationCanceledException)
        {
            if (runGeneration == Volatile.Read(ref _priceRunGeneration))
            {
                ItemSearchSummary = "Lotes interrompidos; o que terminou foi preservado no checkpoint retomável.";
            }
            expansionSpan.Complete();
        }
        catch (Exception exception)
        {
            if (runGeneration == Volatile.Read(ref _priceRunGeneration))
            {
                ItemSearchSummary = $"Falha ao disparar lotes: {exception.Message}";
            }
            expansionSpan.Fail(exception);
        }
        finally
        {
            if (runGeneration == Volatile.Read(ref _priceRunGeneration))
            {
                _activeExpansionExhaustive = false;
                InvalidateLocalPriceCursor();
                SetPriceBusy(false, usesNetwork: false);
            }
        }
    }

    private bool ConfirmExhaustiveItemSearch()
    {
        var candidateContracts = _localItemSearchSummary?.CandidateContracts;
        if (candidateContracts is <= 500)
        {
            return true;
        }

        var amount = candidateContracts is { } known
            ? $"{known:N0} contratações candidatas"
            : "uma quantidade ainda desconhecida de contratações candidatas";
        return MessageBox.Show(
                   $"Esta busca percorrerá {amount} até esgotar o conjunto.\n\n" +
                   "O cache será reutilizado, mas a operação pode fazer muitas chamadas ao PNCP. " +
                   "Você poderá interromper e retomar pelo checkpoint. Continuar?",
                   "Confirmar busca completa de preços",
                   MessageBoxButton.YesNo,
                   MessageBoxImage.Question) == MessageBoxResult.Yes;
    }

    private async Task ApplyPriceFilterAsync()
    {
        var generation = Volatile.Read(ref _contractSearchGeneration);
        try
        {
            _ = ParsePriceRange();
            CloseMainSearchReport("A faixa foi reaplicada. A recarga não integra a tentativa anterior.");
            SetPriceBusy(true, usesNetwork: false);
            await ReloadAllDiscoveredRowsAsync(CancellationToken.None).ConfigureAwait(true);
            if (generation != Volatile.Read(ref _contractSearchGeneration)) return;
            ItemSearchSummary =
                $"Faixa aplicada aos valores unitários homologados ativos: {ItemSearchRows.Count:N0} linha(s). " +
                BuildSearchTrafficSummary();
        }
        catch (Exception exception)
        {
            ItemSearchSummary = exception.Message;
        }
        finally
        {
            SetPriceBusy(false, usesNetwork: false);
        }
    }

    private async Task ReloadAllDiscoveredRowsAsync(CancellationToken cancellationToken)
    {
        if (IsCompoundSearch)
        {
            await ReloadCompoundPricesAtomicallyAsync(cancellationToken).ConfigureAwait(true);
            return;
        }
        var generation = Volatile.Read(ref _contractSearchGeneration);
        var dataVersion = _localPriceDataVersion;
        var (minimum, maximum) = ParsePriceRange();
        var pagesToRestore = Math.Max(1, CurrentItemPage);
        _localPricePage = 0;
        _localPriceCursor = null;
        _localPricesNeedRefresh = false;
        _hasMoreLocalPriceRows = false;
        _localPriceRowsLoaded = 0;
        _temporaryPriceCursor = null;
        _temporaryPricePagingStarted = false;
        _hasMoreTemporaryPriceRows = false;
        _temporaryPriceRowsLoaded = 0;
        CurrentItemPage = 0;
        ResetCurrentItemRows();
        for (var index = 0; index < pagesToRestore; index++)
        {
            await LoadNextStoredPricePageAsync(cancellationToken, minimum, maximum)
                .ConfigureAwait(true);
            if (generation != Volatile.Read(ref _contractSearchGeneration) || dataVersion != _localPriceDataVersion) return;
            if (!HasMoreStoredPriceRows)
            {
                break;
            }
        }
    }

    private void InvalidateLocalPriceCursor()
    {
        CloseMainSearchReport("O banco local mudou durante o recorte.");
        _localPriceDataVersion++;
        _itemResultBuffer.Clear();
        _localPendingApplyKeys.Clear();
        _localPriceCursor = null;
        _localPricePage = 0;
        _localPricesNeedRefresh = _activeItemSearchExpression is not null;
        _hasMoreLocalPriceRows = _localPricesNeedRefresh;
        InvalidateContractResults(clearRows: false);
        if (!IsFileBusy && !IsIndexBusy && !IsForegroundBusy) _ = EnsureContractResultsAsync();
    }

    private async Task ReloadLocalPricesAtomicallyAsync(CancellationToken cancellationToken)
    {
        if (IsCompoundSearch)
        {
            await ReloadCompoundPricesAtomicallyAsync(cancellationToken).ConfigureAwait(true);
            return;
        }
        if (_activeSearchQuery is null || _activeItemSearchExpression is null)
        {
            return;
        }

        var (minimum, maximum) = ParsePriceRange();
        var generation = Volatile.Read(ref _contractSearchGeneration);
        var dataVersion = _localPriceDataVersion;
        var query = _activeSearchQuery;
        var expression = _activeItemSearchExpression;
        var pagesToRestore = Math.Max(1, CurrentItemPage);
        var rows = new List<ItemSearchRow>(pagesToRestore * ItemSearchSessionService.DefaultPageSize);
        PriceCacheLocalCursor? cursor = null;
        PriceCacheLocalPage? lastPage = null;
        for (var pageNumber = 0; pageNumber < pagesToRestore; pageNumber++)
        {
            lastPage = await Task.Run(
                    () => _priceCacheRepository.SearchLocalAfterAsync(
                        query,
                        expression,
                        minimum,
                        maximum,
                        cursor,
                        ItemSearchSessionService.DefaultPageSize,
                        PriceCacheLocalReadOrder.Discovery,
                        cancellationToken: cancellationToken),
                    cancellationToken)
                .ConfigureAwait(true);
            rows.AddRange(lastPage.Rows ?? []);
            cursor = lastPage.Cursor;
            if (!lastPage.HasMore)
            {
                break;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (generation != Volatile.Read(ref _contractSearchGeneration) || dataVersion != _localPriceDataVersion) return;
        ReplaceVisiblePriceRows(rows);
        _localPricesNeedRefresh = false;
        _localPricePage = lastPage?.Page ?? 0;
        _localPriceCursor = lastPage?.Cursor;
        _hasMoreLocalPriceRows = lastPage?.HasMore == true;
        _localPriceRowsLoaded = rows.Count;
        CurrentItemPage = rows.Count > 0 ? Math.Max(1, _localPricePage) : 0;
        HasMoreItemCandidates = HasMoreStoredPriceRows;
        NotifyCommands();
    }

    private void ReplaceVisiblePriceRows(IReadOnlyList<ItemSearchRow> rows)
    {
        using var span = _performanceTelemetry.Begin("ui", "item-results-atomic-apply");
        var selectedKey = SelectedItemSearchRow is { } selected ? RowKey(selected) : null;
        _itemResultBuffer.Clear();
        var replacement = new List<ItemSearchDisplayRow>(_retainedItemRows.Count + rows.Count);
        _visibleItemKeys.Clear();
        _currentItemResultKeys.Clear();
        foreach (var (key, retained) in _retainedItemRows)
        {
            if (_visibleItemKeys.Add(key))
            {
                replacement.Add(retained);
            }
        }

        foreach (var source in rows.Where(MatchesCurrentMainCriteria))
        {
            var display = new ItemSearchDisplayRow(source);
            var key = RowKey(display);
            _currentItemResultKeys.Add(key);
            if (_visibleItemKeys.Add(key))
            {
                replacement.Add(_retainedItemRows.TryGetValue(key, out var retained) ? retained : display);
            }
        }

        ItemSearchRows.ReplaceAll(replacement);
        SelectedItemSearchRow = replacement.FirstOrDefault(row => RowKey(row) == selectedKey);
        span.Complete(replacement.Count);
    }

    private async Task<int> LoadNextStoredPricePageAsync(
        CancellationToken cancellationToken,
        decimal? minimum = null,
        decimal? maximum = null)
    {
        if (IsCompoundSearch)
            return await LoadCompoundPricePageAsync(cancellationToken, minimum, maximum).ConfigureAwait(true);
        if (minimum is null && maximum is null)
        {
            (minimum, maximum) = ParsePriceRange();
        }

        var remaining = ItemSearchSessionService.DefaultPageSize;
        var loaded = 0;
        while (remaining > 0 && (_localPricePage == 0 || _hasMoreLocalPriceRows))
        {
            var previousCursor = _localPriceCursor;
            var local = await LoadLocalPricePageAsync(
                    cancellationToken,
                    minimum,
                    maximum,
                    remaining,
                    loaded,
                    ItemSearchSessionService.DefaultPageSize)
                .ConfigureAwait(true);
            loaded += local;
            remaining = Math.Max(0, remaining - local);
            if (!_hasMoreLocalPriceRows || Equals(previousCursor, _localPriceCursor))
            {
                break;
            }
        }

        if (remaining > 0 && _remotePriceExpansionStarted &&
            (!_temporaryPricePagingStarted || _hasMoreTemporaryPriceRows))
        {
            loaded += await LoadTemporaryPricePageAsync(
                    remaining,
                    cancellationToken,
                    minimum,
                    maximum,
                    loaded,
                    ItemSearchSessionService.DefaultPageSize)
                .ConfigureAwait(true);
        }

        if (loaded > 0)
        {
            CurrentItemPage++;
        }

        HasMoreItemCandidates = HasMoreStoredPriceRows || !_remotePriceExpansionStarted;
        NotifyCommands();
        return loaded;
    }

    private async Task<int> LoadLocalPricePageAsync(
        CancellationToken cancellationToken,
        decimal? minimum = null,
        decimal? maximum = null,
        int pageSize = ItemSearchSessionService.DefaultPageSize,
        int actionRowsAlreadyLoaded = 0,
        int? actionTargetRows = null)
    {
        if (IsCompoundSearch)
            return await LoadCompoundPricePageAsync(cancellationToken, minimum, maximum).ConfigureAwait(true);
        if (_activeSearchQuery is null || _activeItemSearchExpression is null)
        {
            return 0;
        }

        if (minimum is null && maximum is null)
        {
            (minimum, maximum) = ParsePriceRange();
        }

        var requestedRows = Math.Clamp(pageSize, 1, ItemSearchSessionService.DefaultPageSize);
        var targetRows = actionTargetRows ?? requestedRows;
        var generation = Volatile.Read(ref _contractSearchGeneration);
        var dataVersion = _localPriceDataVersion;
        var loaded = 0;
        var loadStarted = Stopwatch.GetTimestamp();
        _localPendingApplyKeys.Clear();
        _localApplyStarted = loadStarted;
        _localApplyGeneration = generation;
        _localAppliedRows = 0;
        var firstProgressRecorded = false;
        var firstRowRecorded = false;
        var progress = new Progress<PriceCacheLocalProgress>(value =>
        {
            if (generation != Volatile.Read(ref _contractSearchGeneration) || dataVersion != _localPriceDataVersion)
            {
                return;
            }

            _localPriceCursor = value.Cursor;
            _localPricePage = value.Cursor?.Page ?? _localPricePage;
            _hasMoreLocalPriceRows = value.HasMore;
            if (!firstProgressRecorded)
            {
                firstProgressRecorded = true;
                _performanceTelemetry.Record(
                    "price-search",
                    "local-first-ui-progress",
                    Stopwatch.GetElapsedTime(loadStarted));
            }

            var added = AppendUniqueRows(value.Rows, localPage: true);
            loaded += added;
            _localPriceRowsLoaded += added;
            if (!firstRowRecorded && added > 0)
            {
                firstRowRecorded = true;
                _performanceTelemetry.Record(
                    "price-search",
                    "local-first-visible-row",
                    Stopwatch.GetElapsedTime(loadStarted),
                    added);
            }
            var message =
                $"{actionRowsAlreadyLoaded + loaded:N0}/{targetRows:N0} preços encontrados no banco local";
            if (value.ContractsExamined > 0)
            {
                message = $"{value.ContractsExamined:N0} contratações examinadas; " + message;
            }
            ItemSearchSummary = value.Completed ? message : message +
                (loaded >= requestedRows ? "; confirmando se há mais resultados…" : "; continuando…");
            StatusText = ItemSearchSummary;
            HasMoreItemCandidates = value.HasMore || !_remotePriceExpansionStarted;
            NotifyCommands();
        });
        _isLocalPricePageLoading = true;
        NotifyCommands();
        try
        {
            var query = _activeSearchQuery;
            var expression = _activeItemSearchExpression;
            var cursor = _localPriceCursor;
            var observation = _mainSearchReport;
            var page = await Task.Run(
                    () => MainSearchReportPage.ReadAsync(_priceCacheRepository, query, expression, minimum, maximum,
                        cursor, requestedRows, progress, cancellationToken, observation),
                    cancellationToken)
                .ConfigureAwait(true);
            if (generation != Volatile.Read(ref _contractSearchGeneration) || dataVersion != _localPriceDataVersion)
            {
                return 0;
            }

            var rows = page.Rows ?? [];
            var finalAdded = AppendUniqueRows(rows, localPage: true);
            loaded += finalAdded;
            _localPriceRowsLoaded += finalAdded;
            await _itemResultBuffer.FlushAsync().ConfigureAwait(true);
            if (generation != Volatile.Read(ref _contractSearchGeneration) || dataVersion != _localPriceDataVersion) return 0;
            _localPricePage = page.Page;
            _localPriceCursor = page.Cursor;
            _hasMoreLocalPriceRows = page.HasMore;
            HasMoreItemCandidates = _hasMoreLocalPriceRows || !_remotePriceExpansionStarted;
            NotifyCommands();
            return loaded;
        }
        finally
        {
            if (generation == Volatile.Read(ref _contractSearchGeneration))
            {
                _isLocalPricePageLoading = false;
                NotifyCommands();
            }
        }
    }

    private async Task<int> LoadTemporaryPricePageAsync(
        int pageSize,
        CancellationToken cancellationToken,
        decimal? minimum = null,
        decimal? maximum = null,
        int actionRowsAlreadyLoaded = 0,
        int? actionTargetRows = null)
    {
        if (pageSize <= 0 || _itemSearchService.CurrentSession is null)
        {
            return 0;
        }

        if (minimum is null && maximum is null)
        {
            (minimum, maximum) = ParsePriceRange();
        }

        var loaded = 0;
        var remaining = Math.Clamp(pageSize, 1, ItemSearchSessionService.DefaultPageSize);
        while (remaining > 0 && (!_temporaryPricePagingStarted || _hasMoreTemporaryPriceRows))
        {
            var page = await _itemSearchService.LoadDiscoveredResultPageAsync(
                    _temporaryPriceCursor,
                    remaining,
                    minimum,
                    maximum,
                    cancellationToken)
                .ConfigureAwait(true);
            var added = AppendUniqueRows(page.Rows);
            loaded += added;
            remaining -= added;
            _temporaryPricePagingStarted = true;
            _temporaryPriceCursor = page.NextCursor;
            _hasMoreTemporaryPriceRows = page.HasMore;
            _temporaryPriceRowsLoaded += page.Rows.Count;
            var totalActionRows = actionRowsAlreadyLoaded + loaded;
            var targetRows = actionTargetRows ?? pageSize;
            ItemSearchSummary =
                $"{totalActionRows:N0}/{targetRows:N0} preços encontrados nos resultados salvos" +
                (page.HasMore && remaining > 0 ? "; continuando…" : string.Empty);
            StatusText = ItemSearchSummary;
            if (!page.HasMore || page.Rows.Count == 0)
            {
                break;
            }
        }

        await _itemResultBuffer.FlushAsync().ConfigureAwait(true);
        NotifyCommands();
        return loaded;
    }

    private void StopItemSearch()
    {
        var wasActive = _isItemSearchActive;
        var wasRevalidating = _isStalePriceRevalidationActive;
        Interlocked.Increment(ref _priceRunGeneration);
        _activeExpansionRemaining = 0;
        _activeExpansionExhaustive = false;
        _priceCancellation?.Cancel();
        _itemSearchService.Stop();
        _hasMoreTemporaryPriceRows = _itemSearchService.CurrentSession is not null;
        SetPriceBusy(false, usesNetwork: false);
        SetItemSearchActive(false);
        HasMoreItemCandidates = false;
        if (wasActive)
        {
            ItemSearchSummary = wasRevalidating
                ? "Revalidação interrompida; os preços locais atuais foram preservados."
                : _isLocalPricePageLoading || _isResultPageLoading
                ? "Pesquisa local interrompida; use Carregar mais resultados para continuar."
                : "Pesquisa local interrompida; os preços já exibidos foram preservados.";
        }

        NotifyCommands();
    }

    private int AppendUniqueRows(IEnumerable<ItemSearchRow> rows, bool localPage = false)
    {
        var pending = new List<ItemSearchDisplayRow>();
        foreach (var row in rows
                     .Where(MatchesCurrentMainCriteria)
                     .Select(item => new ItemSearchDisplayRow(item)))
        {
            var key = RowKey(row);
            _currentItemResultKeys.Add(key);
            if (_visibleItemKeys.Add(key))
            {
                if (localPage) _localPendingApplyKeys.Add(key);
                pending.Add(_retainedItemRows.TryGetValue(key, out var retained) ? retained : row);
            }
        }

        _itemResultBuffer.Enqueue(pending);
        return pending.Count;
    }

    private static string RowKey(ItemSearchDisplayRow row) =>
        $"{row.Contract.PncpId}|{row.Item.ItemNumber}|{row.Result?.ResultSequence.ToString(CultureInfo.InvariantCulture) ?? row.Source.PriceState.ToString()}";

    private void ResetCurrentItemRows()
    {
        _itemResultBuffer.Clear();
        ItemSearchRows.Clear();
        _visibleItemKeys.Clear();
        _currentItemResultKeys.Clear();
        foreach (var (key, row) in _retainedItemRows)
        {
            _visibleItemKeys.Add(key);
            ItemSearchRows.Add(row);
        }
    }

    private async Task RemoveInvalidRetainedPricesAsync(CancellationToken cancellationToken)
    {
        foreach (var (key, retained) in _retainedItemRows.ToArray())
        {
            var stored = await _repository.GetCachedItemResultsAsync(
                    retained.Contract.PncpId,
                    retained.Item.ItemNumber,
                    cancellationToken)
                .ConfigureAwait(true);
            var retainedResult = retained.Result;
            var currentResult = retainedResult is null
                ? null
                : stored?.Results.FirstOrDefault(result =>
                    result.ResultSequence == retainedResult.ResultSequence);
            var remainsCurrent = stored?.IsCurrent == true && currentResult is not null &&
                                 currentResult.ResultStatusId == retainedResult?.ResultStatusId &&
                                 currentResult.HomologatedQuantityScaled == retainedResult?.HomologatedQuantityScaled &&
                                 currentResult.HomologatedUnitValueScaled == retainedResult?.HomologatedUnitValueScaled &&
                                 currentResult.HomologatedTotalValueScaled == retainedResult?.HomologatedTotalValueScaled;
            if (remainsCurrent)
            {
                continue;
            }

            retained.IsPinned = false;
            retained.IsSelectedForBasket = false;
            _retainedItemRows.Remove(key);
        }

        RefreshMarkedPriceHighlights();
        OnPropertyChanged(nameof(SelectedBasketPriceCount));
        OnPropertyChanged(nameof(HasSelectedBasketPrices));
        OnPropertyChanged(nameof(ManualBasketButtonText));
    }

    private void SynchronizeRetainedItemRow(ItemSearchDisplayRow row)
    {
        var key = RowKey(row);
        if (row.IsRetained)
        {
            _retainedItemRows[key] = row;
            var currentIndex = ItemSearchRows.IndexOf(row);
            if (currentIndex > 0)
            {
                ItemSearchRows.Move(currentIndex, 0);
            }
        }
        else
        {
            _retainedItemRows.Remove(key);
            if (!_currentItemResultKeys.Contains(key))
            {
                ItemSearchRows.Remove(row);
                _visibleItemKeys.Remove(key);
                if (ReferenceEquals(SelectedItemSearchRow, row))
                {
                    SelectedItemSearchRow = null;
                }
            }
        }

        RefreshMarkedPriceHighlights();
        OnPropertyChanged(nameof(SelectedBasketPriceCount));
        OnPropertyChanged(nameof(HasSelectedBasketPrices));
        OnPropertyChanged(nameof(ManualBasketButtonText));
    }

    private void UpdateItemSearchProgress(PriceBatchProgress progress, int? runGeneration = null)
    {
        if (runGeneration is { } generation &&
            generation != Volatile.Read(ref _priceRunGeneration))
        {
            return;
        }

        if (runGeneration is not null && !_activeExpansionExhaustive)
        {
            _activeExpansionRemaining = Math.Max(
                0,
                progress.RequestedContracts - progress.ProcessedContracts);
        }
        _hasMoreTemporaryPriceRows =
            progress.AvailableSessionRows > _temporaryPriceRowsLoaded;
        var remaining = _localItemSearchSummary is null
            ? string.Empty
            : $"; restantes estimadas: {Math.Max(0, _localItemSearchSummary.CandidateContracts - progress.ContractsScanned):N0}";
        PriceSearchProgress = progress.CandidateSetExhausted
            ? 100d
            : progress.RequestedContracts <= 0
                ? 0d
                : Math.Min(100d, progress.ProcessedContracts * 100d / progress.RequestedContracts);
        ItemSearchSummary =
            $"{BuildLocalSearchSummary()} {progress.Message} Etapa {progress.GeographicStage}; " +
            $"itens: {progress.MatchedItems:N0}; preços revelados: {progress.RevealedPrices:N0}; " +
            $"cobertura API: {progress.ExpandedContracts:N0}; " +
            $"resolvidas pelo cache: {progress.FullyResolvedContracts:N0}; " +
            $"parcela local: {progress.CachedContractsProcessedInSlice:N0}/" +
            $"{Math.Max(1, progress.CachedContractsPerSlice):N0}; " +
            $"parcelas concluídas: {progress.CompletedCacheSlices:N0}; " +
            $"candidatas examinadas: {progress.ContractsScanned:N0}{remaining}; " +
            $"listas reutilizadas: {progress.CachedItemListsReused:N0}; " +
            $"chamadas de listas/resultados: {progress.ItemListCalls:N0}/{progress.ItemResultCalls:N0}; " +
            $"resultados temporários disponíveis: {progress.AvailableSessionRows:N0}; " +
            $"falhas na sessão: {progress.TotalFailedCalls:N0}. {BuildSearchTrafficSummary()}";
        NotifyCommands();
    }

    private string BuildRemainingCandidates(int examined) => _localItemSearchSummary is null
        ? "restantes ainda não estimadas"
        : $"{Math.Max(0, _localItemSearchSummary.CandidateContracts - examined):N0} candidata(s) restante(s) estimada(s)";

    private string BuildLocalSearchSummary() => _localItemSearchSummary is null
        ? "Contagem local parcial indisponível."
        : $"Banco local: {_localItemSearchSummary.CandidateContracts:N0} contratação(ões) candidata(s) (total exato); " +
          $"{_localItemSearchSummary.CachedMatchingItems:N0} item(ns) compatível(is) no cache (parcial); " +
          $"{_localItemSearchSummary.CachedItemsWithActivePrices:N0} item(ns) com preço ativo salvo (parcial); " +
          $"{_localPriceRowsLoaded:N0} preço(s) permanente(s) e " +
          $"{_temporaryPriceRowsLoaded:N0} temporário(s) exibido(s).";

    private string BuildSearchTrafficSummary()
    {
        var baseline = _searchTelemetryBaseline;
        var current = _telemetry.GetSnapshot();
        var scheduler = _requestScheduler.GetSnapshot();
        var cooldown = scheduler.GrowthBlockedUntil is { } blockedUntil && blockedUntil > DateTimeOffset.UtcNow
            ? $"cooldown por {Math.Ceiling((blockedUntil - DateTimeOffset.UtcNow).TotalSeconds):N0}s"
            : "sem cooldown";
        var latency = scheduler.RollingP50 is { } p50 && scheduler.RollingP95 is { } p95
            ? $"p50 {p50.TotalSeconds:N1}s; p95 {p95.TotalSeconds:N1}s; " +
              $"vazão {scheduler.RollingThroughput:N2} req/s"
            : "latência móvel aguardando amostra";
        var lastReduction = string.IsNullOrWhiteSpace(scheduler.LastReductionReason)
            ? "sem recuo registrado"
            : $"último recuo: {scheduler.LastReductionReason}";
        var lastChange = scheduler.LastConcurrencyChangeAt is { } changedAt
            ? $"mudança às {changedAt.ToLocalTime():HH:mm:ss}"
            : "mudança ainda não registrada";
        var concurrency =
            $"Concorrência: {scheduler.EffectiveConcurrency}/{scheduler.MaximumConcurrency}; " +
            $"ativas/fila: {scheduler.ActiveRequests:N0}/{scheduler.TotalQueued:N0}; " +
            $"sequência 2xx: {scheduler.ConsecutiveSuccesses:N0}; " +
            $"reduções: {scheduler.ConcurrencyReductions:N0}; {latency}; " +
            $"{lastReduction}; {lastChange}; {cooldown}";
        if (baseline is null)
        {
            return $"Rede da sessão: {FormatBytes(current.TotalBytesReceived)}. {concurrency}.";
        }

        var listCalls = Math.Max(0, current[PncpRequestCategory.ItemLists].Calls - baseline[PncpRequestCategory.ItemLists].Calls);
        var resultCalls = Math.Max(0, current[PncpRequestCategory.ItemResults].Calls - baseline[PncpRequestCategory.ItemResults].Calls);
        var listBytes = Math.Max(
            0,
            current[PncpRequestCategory.ItemLists].BytesReceived - baseline[PncpRequestCategory.ItemLists].BytesReceived);
        var resultBytes = Math.Max(
            0,
            current[PncpRequestCategory.ItemResults].BytesReceived - baseline[PncpRequestCategory.ItemResults].BytesReceived);
        var listDuration = SubtractNonNegative(
            current[PncpRequestCategory.ItemLists].TotalDuration,
            baseline[PncpRequestCategory.ItemLists].TotalDuration);
        var resultDuration = SubtractNonNegative(
            current[PncpRequestCategory.ItemResults].TotalDuration,
            baseline[PncpRequestCategory.ItemResults].TotalDuration);
        return $"Rede: {FormatBytes(listBytes + resultBytes)} ({listCalls:N0} lista(s), {resultCalls:N0} resultado(s)); " +
               $"médias: lista {FormatCallAverage(listBytes, listDuration, listCalls)}, " +
               $"resultado {FormatCallAverage(resultBytes, resultDuration, resultCalls)}. {concurrency}.";
    }

    private (long Bytes, TimeSpan Duration, long AverageBytes, TimeSpan AverageDuration) BuildPriceBatchProjection(
        int requestedItems)
    {
        var current = _telemetry.GetSnapshot()[PncpRequestCategory.ItemResults];
        var baseline = _searchTelemetryBaseline?[PncpRequestCategory.ItemResults];
        var sessionCalls = Math.Max(0, current.Calls - (baseline?.Calls ?? current.Calls));
        var sessionBytes = Math.Max(0, current.BytesReceived - (baseline?.BytesReceived ?? current.BytesReceived));
        var sessionDuration = SubtractNonNegative(
            current.TotalDuration,
            baseline?.TotalDuration ?? current.TotalDuration);
        var averageBytes = sessionCalls > 0
            ? Math.Max(1, sessionBytes / sessionCalls)
            : current.Calls > 0
                ? Math.Max(1, (long)Math.Ceiling(current.AverageBytesPerCall))
                : 1_240L;
        var averageDuration = sessionCalls > 0
            ? TimeSpan.FromTicks(Math.Max(1, sessionDuration.Ticks / sessionCalls))
            : current.Calls > 0 && current.AverageDuration > TimeSpan.Zero
                ? current.AverageDuration
                : TimeSpan.FromSeconds(1);
        var projectedSeconds = Math.Max(1d, averageDuration.TotalSeconds * requestedItems / 2d);
        return (
            checked(averageBytes * requestedItems),
            TimeSpan.FromSeconds(projectedSeconds),
            averageBytes,
            averageDuration);
    }

    private static string FormatCallAverage(long bytes, TimeSpan duration, long calls)
    {
        if (calls <= 0)
        {
            return "ainda não medida";
        }

        return $"{FormatBytes(bytes / calls)}/chamada em {FormatDuration(TimeSpan.FromTicks(duration.Ticks / calls))}";
    }

    private static TimeSpan SubtractNonNegative(TimeSpan value, TimeSpan baseline) =>
        value > baseline ? value - baseline : TimeSpan.Zero;

    private async Task CalculatePreflightAsync()
    {
        await RunIndexOperationAsync(CalculatePreflightCoreAsync, showErrorDialog: true).ConfigureAwait(true);
    }

    private async Task CalculatePreflightCoreAsync(CancellationToken cancellationToken)
    {
        var endDate = DateOnly.FromDateTime(DateTime.Today);
        var startDate = DataWindow.Start(endDate);
        var progress = new Progress<string>(message => StatusText = message);
        Preflight = await _preflightService.CalculateAsync(
            startDate,
            endDate,
            GeoScope.All,
            _dataFolder,
            progress,
            cancellationToken).ConfigureAwait(true);
        PreflightSummary = BuildPreflightSummary(Preflight);
        StatusText = "Estimativa concluída. Revise os números antes de baixar.";
    }

    private async Task StartSyncAsync()
    {
        if (IsIndexBusy)
        {
            return;
        }

        Preflight = null;
        bool? requiresInitialEstimate = null;
        await RunIndexOperationAsync(async cancellationToken =>
        {
            requiresInitialEstimate = await _preflightService.RequiresInitialEstimateAsync(_repository, cancellationToken)
                .ConfigureAwait(true);
        }, showErrorDialog: true).ConfigureAwait(true);
        if (requiresInitialEstimate is null) return;
        if (!requiresInitialEstimate.Value)
        {
            PreflightSummary = "Base existente: Atualizar retoma as pendências sem repetir a contagem nacional.";
            await RunIndexOperationAsync(SynchronizeManuallyAsync, showErrorDialog: true, supportsPause: true)
                .ConfigureAwait(true);
            return;
        }

        await RunIndexOperationAsync(CalculatePreflightCoreAsync, showErrorDialog: true).ConfigureAwait(true);
        var preflight = Preflight;
        if (preflight is null)
        {
            return;
        }

        if (!preflight.HasEnoughSpace)
        {
            MessageBox.Show(
                "Não há espaço livre suficiente para o banco estimado e a margem de segurança.",
                "Espaço insuficiente",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var confirmation = MessageBox.Show(
            $"CONFIRMAR CARGA DO PNCP\n\n" +
            $"Período: {preflight.StartDate:dd/MM/yyyy} a {preflight.EndDate:dd/MM/yyyy}\n" +
            $"Contratações: {preflight.ExactContractCount:N0}\n" +
            $"Transferência estimada: {FormatBytes(preflight.EstimatedTransferBytes)}\n" +
            $"Banco estimado: {FormatBytes(preflight.EstimatedDatabaseMinBytes)} a {FormatBytes(preflight.EstimatedDatabaseMaxBytes)}\n" +
            $"Itens e preços: estimativa adicional de {FormatBytes(preflight.EstimatedFullCacheMinBytes)} a {FormatBytes(preflight.EstimatedFullCacheMaxBytes)}\n" +
            "PDFs: 0 bytes\n\n" +
            "Atualizar repetirá as três etapas automaticamente até concluir ou até você pausar/cancelar. Não haverá downloads automáticos após a conclusão.",
            "Confirmar tamanho e iniciar",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirmation != MessageBoxResult.Yes)
        {
            return;
        }

        await RunIndexOperationAsync(
            SynchronizeManuallyAsync,
            showErrorDialog: true,
            supportsPause: true).ConfigureAwait(true);
    }

    private async Task SynchronizeManuallyAsync(CancellationToken cancellationToken)
    {
        _manualUpdateRunning = true;
        _manualUpdateCycle = 0;
        _manualUpdateRetryAt = null;
        ManualUpdateProgress = 0;
        OnPropertyChanged(nameof(IsIndexProgressIndeterminate));
        _diagnosticLog.Info("manual-update", "Atualização manual iniciada.");
        if (_maintenanceCoordinator.GetDecision().Resources.Pressure == SystemResourcePressure.Critical)
        {
            _indexPausedForMemoryPressure = true;
            ApplyIndexPauseState();
            StatusText = "Atualização aguardando a recuperação da memória; checkpoints preservados.";
            _diagnosticLog.Warning("manual-update", "Iniciada sob pressão crítica de memória; aguardando recuperação.");
        }
        using var aggressive = _requestScheduler.EnableAggressiveBackgroundRequests();
        long lastRetryReport = 0;
        var retryProgress = new Progress<string>(message =>
        {
            if (IsIndexBusy && !IsIndexPaused && _indexUpdateStage > 0 &&
                Stopwatch.GetElapsedTime(lastRetryReport) >= TimeSpan.FromSeconds(1))
            {
                lastRetryReport = Stopwatch.GetTimestamp();
                StatusText = $"{_indexUpdateStage}/3 — {message}";
            }
        });
        using var retryScope = PncpRequestOptions.BeginScope(PncpRequestPriority.IndexMaintenance,
            retryTransientFailures: true, waitForResume: _syncService.WaitWhilePausedAsync,
            retryProgress: retryProgress);
        try
        {
            var today = DateOnly.FromDateTime(DateTime.Today);
            var start = DataWindow.Start(today);
            var itemPolicy = await _priceCacheRepository.GetPolicyAsync(cancellationToken);
            if (!itemPolicy.Authorized || !itemPolicy.Enabled)
                await _priceCacheRepository.SetAuthorizationAsync(true, start, today, cancellationToken);
            await _priceCacheRepository.SetPausedAsync(false, cancellationToken: cancellationToken);
            var pricePolicy = await _priceCacheRepository.GetNationalPriceIndexPolicyAsync(cancellationToken);
            if (!pricePolicy.Authorized || !pricePolicy.Enabled)
                await _priceCacheRepository.SetNationalPriceIndexAuthorizationAsync(true, start, today, cancellationToken);
            await _priceCacheRepository.SetNationalPriceIndexPausedAsync(false, cancellationToken: cancellationToken);
            await new OfficialUpdateService(_calibrationService.Connections).PrepareRevalidationAsync(cancellationToken);
            await RefreshCoverageAsync(cancellationToken).ConfigureAwait(true);
            UpdatePriceCacheProgress(await _priceCacheRepository.GetProgressAsync(cancellationToken));
            UpdateNationalPriceIndexProgress(await _priceCacheRepository.GetNationalPriceIndexProgressAsync(cancellationToken));

            var parallel = _requestScheduler.GetSnapshot().MaximumConcurrency;
            var contractsComplete = false;
            var retryDelay = TimeSpan.FromMinutes(1);
            long previousCoverage = 0, previousItems = 0, previousPrices = 0;
            for (var cycle = 1; ; cycle++)
            {
                var currentCycle = cycle;
                cancellationToken.ThrowIfCancellationRequested();
                await _syncService.WaitWhilePausedAsync(cancellationToken);
                if (today != DateOnly.FromDateTime(DateTime.Today))
                {
                    today = DateOnly.FromDateTime(DateTime.Today);
                    start = DataWindow.Start(today);
                    contractsComplete = false;
                }
                _manualUpdateCycle = cycle;
                SetIndexUpdateStage(1);
                _diagnosticLog.Info("manual-update", $"Ciclo {cycle} iniciado.");
                string? contractFailure = null;
                var ranContracts = !contractsComplete;
                if (ranContracts)
                {
                    StatusText = $"Ciclo {cycle} — 1/3: atualizando contratações PNCP…";
                    Task? coverageProgressRefresh = null;
                    long lastCoverageRefresh = 0;
                    var contractProgress = new Progress<SyncProgress>(p =>
                    {
                        if (!_manualUpdateRunning || _manualUpdateCycle != currentCycle || _indexUpdateStage != 1) return;
                        StatusText = $"Ciclo {currentCycle} — 1/3: {p.Message} ({p.CompletedPartitions}/{p.TotalPartitions} partições deste lote)";
                        if (coverageProgressRefresh?.IsCompleted != false &&
                            Stopwatch.GetElapsedTime(lastCoverageRefresh) >= TimeSpan.FromSeconds(5))
                        {
                            lastCoverageRefresh = Stopwatch.GetTimestamp();
                            coverageProgressRefresh = RefreshCoverageAsync(cancellationToken);
                        }
                    });
                    try
                    {
                        await Task.Run(() => _autoSyncCoordinator.SynchronizeAsync(contractProgress, cancellationToken, parallel), cancellationToken).ConfigureAwait(true);
                    }
                    catch (Exception exception) when (PncpClient.IsTransientFailure(exception))
                    {
                        contractFailure = GetSynchronizationErrorMessage(exception);
                    }

                    if (coverageProgressRefresh is not null)
                        await coverageProgressRefresh.ConfigureAwait(true);
                    if (contractFailure is null)
                    {
                        var state = await Task.Run(() => _repository.GetDatasetStateAsync(cancellationToken), cancellationToken);
                        contractsComplete = state.StartDate is { } storedStart && storedStart <= start &&
                            state.EndDate is { } storedEnd && storedEnd >= today &&
                            state.LastSuccessfulSync is { } lastSync && lastSync.LocalDateTime.Date >= DateTime.Today &&
                            _repository is ICoverageRepository coverage &&
                            await coverage.IsCoverageCompleteAsync(start, today, cancellationToken);
                    }
                    await RefreshCoverageAsync(cancellationToken).ConfigureAwait(true);
                }
                _diagnosticLog.Info("manual-update", $"Ciclo {cycle}, contratações: " +
                    $"concluídas={contractsComplete}; falha_transitória={contractFailure ?? "nenhuma"}.");

                cancellationToken.ThrowIfCancellationRequested();
                SetIndexUpdateStage(2);
                StatusText = $"Ciclo {cycle} — 2/3: listas de itens" +
                    (contractsComplete ? "…" : " dos contratos disponíveis…");
                var items = await _priceCacheRepository.GetProgressAsync(cancellationToken);
                var ranItems = ranContracts || items.Status != PriceCacheStatus.Complete ||
                    items.PendingContracts + items.FailedContracts > 0;
                if (ranItems)
                {
                    var itemProgress = new Progress<PriceCacheProgress>(p =>
                    {
                        if (!_manualUpdateRunning || _manualUpdateCycle != currentCycle || _indexUpdateStage != 2) return;
                        UpdatePriceCacheProgress(p);
                        StatusText = $"Ciclo {currentCycle} — 2/3: itens {p.CompletedContracts:N0}/{p.TotalContracts:N0}; pendências {p.PendingContracts + p.FailedContracts:N0}";
                    });
                    await Task.Run(() => _priceCacheService.SynchronizeAggressivelyAsync(parallel, itemProgress, cancellationToken), cancellationToken);
                    items = await _priceCacheRepository.GetProgressAsync(cancellationToken);
                }
                UpdatePriceCacheProgress(items);
                _diagnosticLog.Info("manual-update", $"Ciclo {cycle}, listas: status={items.Status}; " +
                    $"completos={items.CompletedContracts}; pendentes={items.PendingContracts}; falhos={items.FailedContracts}.");
                if (items.Status is PriceCacheStatus.Paused or PriceCacheStatus.InsufficientSpace or
                    PriceCacheStatus.Disabled or PriceCacheStatus.NotAuthorized)
                {
                    StatusText = $"Atualização pausada nas listas de itens. {items.Message}";
                    _diagnosticLog.Warning("manual-update", $"Ciclo {cycle} interrompido nas listas: " +
                        $"status={items.Status}; motivo={items.Message}");
                    return;
                }

                cancellationToken.ThrowIfCancellationRequested();
                SetIndexUpdateStage(3);
                StatusText = $"Ciclo {cycle} — 3/3: preços dos itens disponíveis…";
                var prices = await _priceCacheRepository.GetNationalPriceIndexProgressAsync(cancellationToken);
                if (ranItems || items.Status != PriceCacheStatus.Complete || prices.Status != PriceCacheStatus.Complete ||
                    prices.PendingContracts + prices.FailedContracts > 0)
                {
                    var priceProgress = new Progress<NationalPriceIndexProgress>(p =>
                    {
                        if (!_manualUpdateRunning || _manualUpdateCycle != currentCycle || _indexUpdateStage != 3) return;
                        UpdateNationalPriceIndexProgress(p);
                        StatusText = $"Ciclo {currentCycle} — 3/3: preços {p.CompletedItems:N0}/{p.EligibleItems:N0}; pendências {p.PendingContracts + p.FailedContracts:N0}";
                    });
                    await Task.Run(() => _nationalPriceIndexService.SynchronizeAggressivelyAsync(parallel, priceProgress, cancellationToken), cancellationToken);
                    prices = await _priceCacheRepository.GetNationalPriceIndexProgressAsync(cancellationToken);
                }
                UpdateNationalPriceIndexProgress(prices);
                _diagnosticLog.Info("manual-update", $"Ciclo {cycle}, preços: status={prices.Status}; " +
                    $"itens={prices.CompletedItems}/{prices.EligibleItems}; " +
                    $"pendentes={prices.PendingContracts}; falhos={prices.FailedContracts}.");
                if (prices.Status is PriceCacheStatus.Paused or PriceCacheStatus.InsufficientSpace or
                    PriceCacheStatus.Disabled or PriceCacheStatus.NotAuthorized)
                {
                    StatusText = $"Atualização pausada nos preços. {prices.Message}";
                    _diagnosticLog.Warning("manual-update", $"Ciclo {cycle} interrompido nos preços: " +
                        $"status={prices.Status}; motivo={prices.Message}");
                    return;
                }

                if (contractsComplete && items.Status == PriceCacheStatus.Complete &&
                    items.PendingContracts == 0 && items.FailedContracts == 0 &&
                    items.CompletedContracts >= items.TotalContracts &&
                    prices.Status == PriceCacheStatus.Complete &&
                    prices.PendingContracts == 0 && prices.FailedContracts == 0 &&
                    prices.CompletedItems >= prices.EligibleItems)
                {
                    await _repository.MarkOptimizePendingAsync(cancellationToken).ConfigureAwait(true);
                    _lastOptimizeDate = null;
                    StatusText = $"Atualização concluída em {cycle:N0} ciclo(s); contratações, listas e preços completos.";
                    _diagnosticLog.Info("manual-update", $"Atualização concluída após {cycle} ciclo(s), " +
                        "sem pendências nas contratações, listas e preços.");
                    await RefreshDatasetSummaryAsync().ConfigureAwait(true);
                    await RefreshCoverageAsync().ConfigureAwait(true);
                    ManualUpdateProgress = 100;
                    return;
                }

                var currentCoverage = CoverageDays.Sum(day => (long)day.CompletedModalities);
                var madeProgress = currentCoverage > previousCoverage ||
                    items.CompletedContracts > previousItems || prices.CompletedItems > previousPrices;
                previousCoverage = currentCoverage;
                previousItems = items.CompletedContracts;
                previousPrices = prices.CompletedItems;
                retryDelay = contractFailure is not null ? SyncService.AutomaticRetryDelay :
                    madeProgress ? TimeSpan.FromMinutes(1) :
                    TimeSpan.FromMinutes(Math.Min(10, retryDelay.TotalMinutes * 2));
                var waitingForCheckpoint = false;
                if (contractsComplete && items.PendingContracts == 0 && prices.PendingContracts == 0)
                {
                    var itemRetry = items.FailedContracts > 0
                        ? await _priceCacheRepository.GetNextRetryAtAsync(prices: false, cancellationToken)
                        : null;
                    var priceRetry = prices.FailedContracts > 0
                        ? await _priceCacheRepository.GetNextRetryAtAsync(prices: true, cancellationToken)
                        : null;
                    DateTimeOffset? nextRetry = itemRetry is { } itemAt && priceRetry is { } priceAt
                        ? (itemAt <= priceAt ? itemAt : priceAt)
                        : itemRetry ?? priceRetry;
                    if (nextRetry is { } eligibleAt && eligibleAt > DateTimeOffset.UtcNow)
                    {
                        waitingForCheckpoint = eligibleAt - DateTimeOffset.UtcNow > retryDelay;
                        retryDelay = TimeSpan.FromTicks(Math.Max(retryDelay.Ticks,
                            (eligibleAt - DateTimeOffset.UtcNow).Ticks));
                    }
                }
                SetIndexUpdateStage(0);
                _manualUpdateRetryAt = DateTimeOffset.Now.Add(retryDelay);
                OnPropertyChanged(nameof(IndexActivityText));
                StatusText = $"Ciclo {cycle} com pendências: contratações {(contractsComplete ? "concluídas" : "pendentes")}; " +
                    $"listas {items.PendingContracts + items.FailedContracts:N0}; preços {prices.PendingContracts + prices.FailedContracts:N0}. " +
                    $"Nova tentativa em {FormatDuration(retryDelay)}." +
                    (waitingForCheckpoint ? " Aguardando o horário do próximo checkpoint PNCP." : "") +
                    (contractFailure is null ? "" : $" {contractFailure}");
                _diagnosticLog.Info("manual-update", $"Ciclo {cycle} com pendências. " +
                    $"Nova tentativa em {_manualUpdateRetryAt.Value:O}; " +
                    $"aguardando_checkpoint={waitingForCheckpoint}; " +
                    $"contratações_concluídas={contractsComplete}; " +
                    $"listas_pendentes={items.PendingContracts + items.FailedContracts}; " +
                    $"preços_pendentes={prices.PendingContracts + prices.FailedContracts}.");
                await Task.Delay(retryDelay, cancellationToken).ConfigureAwait(true);
                _manualUpdateRetryAt = null;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _diagnosticLog.Warning("manual-update", $"Cancelada no ciclo {_manualUpdateCycle}; checkpoints preservados.");
            throw;
        }
        catch (Exception exception)
        {
            _diagnosticLog.Error("manual-update", $"Falha no ciclo {_manualUpdateCycle}.", exception);
            throw;
        }
        finally
        {
            _manualUpdateRunning = false;
            _manualUpdateCycle = 0;
            _manualUpdateRetryAt = null;
            OnPropertyChanged(nameof(IsIndexProgressIndeterminate));
            OnPropertyChanged(nameof(IndexActivityText));
        }
    }

    private async Task<bool> TryRunAutomaticMaintenanceAsync(
        TimeSpan? sliceDuration,
        CancellationToken visibleActivityCancellation)
    {
        if (IsIndexBusy || IsCatalogBusy || IsFileBusy || _automaticMaintenanceRunning || _disposed)
        {
            return false;
        }

        var inspection = await Task.Run(async () =>
        {
            var state = await _repository.GetDatasetStateAsync(visibleActivityCancellation)
                .ConfigureAwait(false);
            var incomplete = await _repository.GetLatestIncompleteSyncAsync(visibleActivityCancellation)
                .ConfigureAwait(false);
            var today = DateOnly.FromDateTime(DateTime.Today);
            var targetStart = DataWindow.Start(today);
            var coverageComplete = _repository is ICoverageRepository coverage &&
                                   await coverage.IsCoverageCompleteAsync(
                                           targetStart,
                                           today,
                                           visibleActivityCancellation)
                                       .ConfigureAwait(false);
            return (State: state, Incomplete: incomplete, Today: today, CoverageComplete: coverageComplete);
        }, visibleActivityCancellation).ConfigureAwait(true);
        var state = inspection.State;
        var incomplete = inspection.Incomplete;
        if (state.LastSuccessfulSync is null && incomplete is null)
        {
            return false;
        }

        if (state.EndDate >= inspection.Today &&
            state.LastSuccessfulSync?.LocalDateTime.Date >= DateTime.Today &&
            inspection.CoverageComplete)
        {
            return false;
        }

        _automaticMaintenanceRunning = true;
        NotifyCommands();
        using var phaseSpan = _performanceTelemetry.Begin("maintenance", "coverage");
        try
        {
            await RunIndexOperationAsync(async cancellationToken =>
            {
                StatusText = "Manutenção automática: recuperando os dias ausentes mais recentes…";
                using var sliceCancellation = CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken,
                    visibleActivityCancellation);
                if (sliceDuration is { } budget)
                {
                    sliceCancellation.CancelAfter(budget);
                }
                try
                {
                    var progress = CreateSyncProgress();
                    await Task.Run(
                            () => _autoSyncCoordinator.SynchronizeAsync(
                                progress,
                                sliceCancellation.Token,
                                IsAnyAggressivePncpMode ? _requestScheduler.GetSnapshot().MaximumConcurrency : 2),
                            sliceCancellation.Token)
                        .ConfigureAwait(true);
                    await _repository.MarkOptimizePendingAsync(sliceCancellation.Token).ConfigureAwait(true);
                    _lastOptimizeDate = null;
                    OperationProgress = 100;
                    StatusText = "Manutenção automática concluída.";
                }
                catch (OperationCanceledException) when (
                    !cancellationToken.IsCancellationRequested && sliceCancellation.IsCancellationRequested)
                {
                    StatusText = "Fatia da cobertura concluída; checkpoints preservados.";
                }

                sliceCancellation.Token.ThrowIfCancellationRequested();
                await RefreshDatasetSummaryAsync(sliceCancellation.Token).ConfigureAwait(true);
                await RefreshCoverageAsync(sliceCancellation.Token).ConfigureAwait(true);
            }, showErrorDialog: false, supportsPause: true).ConfigureAwait(true);
            phaseSpan.Complete();
            return true;
        }
        catch (OperationCanceledException)
        {
            phaseSpan.Complete();
            throw;
        }
        catch (Exception exception)
        {
            phaseSpan.Fail(exception);
            throw;
        }
        finally
        {
            _automaticMaintenanceRunning = false;
            NotifyCommands();
        }
    }

    private IProgress<SyncProgress> CreateSyncProgress(string prefix = "") => new Progress<SyncProgress>(item =>
    {
        OperationProgress = item.Percentage;
        StatusText = $"{prefix}{item.Message} - {item.ContractsSaved:N0} registro(s) gravado(s)";
        if (item.CompletedPartitions == item.TotalPartitions || item.CompletedPartitions % 10 == 0)
        {
            _ = RefreshCoverageAsync();
        }
    });

    private async Task RunIndexOperationAsync(
        Func<CancellationToken, Task> action,
        bool showErrorDialog,
        bool supportsPause = false)
    {
        if (IsIndexBusy)
        {
            return;
        }

        IsIndexBusy = true;
        _indexPausedByUser = false;
        _indexPausedForVisibleActivity = false;
        _indexPausedForMemoryPressure = false;
        IsIndexPaused = false;
        _canPauseIndex = supportsPause;
        OperationProgress = 0;
        _indexCancellation = new CancellationTokenSource();
        NotifyCommands();
        try
        {
            using var backgroundSuppression = supportsPause ? null : _requestScheduler.SuppressBackgroundRequests();
            using var requestScope = PncpRequestOptions.BeginScope(PncpRequestPriority.IndexMaintenance);
            await action(_indexCancellation.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            StatusText = "Sincronização interrompida; os checkpoints foram preservados.";
        }
        catch (Exception exception)
        {
            var message = GetSynchronizationErrorMessage(exception);
            StatusText = $"Atualização pendente: {message}";
            if (HasHttpStatus(exception, HttpStatusCode.GatewayTimeout) && !_disposed)
            {
                if (!_automaticMaintenanceRunning)
                {
                    ScheduleNextMaintenance(SyncService.AutomaticRetryDelay);
                }
            }

            if (showErrorDialog)
            {
                await DiagnosticEmailDialog.ShowErrorAsync(exception, message, "PNCP King");
            }
        }
        finally
        {
            _indexPausedByUser = false;
            _indexPausedForVisibleActivity = false;
            _indexPausedForMemoryPressure = false;
            if (_syncService.IsPaused)
            {
                _syncService.Resume();
            }

            _priceCacheService.Resume();
            _nationalPriceIndexService.Resume();
            IsIndexPaused = false;
            _canPauseIndex = false;
            _indexCancellation.Dispose();
            _indexCancellation = null;
            IsIndexBusy = false;
            SetIndexUpdateStage(0);
            if (supportsPause) InvalidateLocalPriceCursor();
            NotifyCommands();
        }
    }

    private async Task HydrateSelectedAsync(bool forceRefresh)
    {
        var contract = SelectedContract;
        if (contract is null || IsForegroundBusy)
        {
            return;
        }

        IsForegroundBusy = true;
        _foregroundCancellation = new CancellationTokenSource();
        try
        {
            using var backgroundSuppression = _requestScheduler.SuppressBackgroundRequests();
            await _priceCacheRepository.MarkContractPinnedAsync(
                    contract.PncpId,
                    _foregroundCancellation.Token)
                .ConfigureAwait(true);
            using var requestScope = PncpRequestOptions.BeginScope(PncpRequestPriority.UserSelectedItem);
            StatusText = "Carregando a lista completa da contratação…";
            var preparation = await _hydrationService.PrepareAsync(
                contract,
                forceRefresh,
                _foregroundCancellation.Token).ConfigureAwait(true);
            await RefreshContractItemRowsAsync().ConfigureAwait(true);
            if (preparation.ItemsToConsult == 0)
            {
                ItemSummary = preparation.ItemsWithResult == 0
                    ? $"{preparation.TotalItems:N0} item(ns); nenhum marcado com resultado homologado."
                    : "Todos os resultados desta contratação já estão no cache permanente.";
                return;
            }

            if (MessageBox.Show(
                    $"Itens: {preparation.TotalItems:N0}\n" +
                    $"Consultas de resultado necessárias: {preparation.ItemsToConsult:N0}\n" +
                    $"Tempo estimado: {FormatDurationRange(preparation.EstimatedMinimumDuration, preparation.EstimatedMaximumDuration)}.\n\n" +
                    "Guardar estes resultados no cache permanente?",
                    "Atualizar contratação",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                return;
            }

            var progress = new Progress<HydrationProgress>(item =>
            {
                ItemSummary = $"{item.Message}. Falhas: {item.FailedItems:N0}.";
                if (item.CompletedItems == item.TotalItemsWithResult || item.CompletedItems % 10 == 0)
                {
                    _ = RefreshContractItemRowsAsync();
                }
            });
            await _hydrationService.HydratePreparedAsync(
                contract,
                forceRefresh,
                progress,
                _foregroundCancellation.Token).ConfigureAwait(true);
            await RefreshContractItemRowsAsync().ConfigureAwait(true);
            StatusText = "Cache permanente da contratação atualizado.";
        }
        catch (OperationCanceledException)
        {
            StatusText = "Consulta manual interrompida; itens pendentes foram preservados.";
        }
        catch (Exception exception)
        {
            StatusText = $"Falha ao atualizar a contratação: {exception.Message}";
        }
        finally
        {
            _foregroundCancellation.Dispose();
            _foregroundCancellation = null;
            IsForegroundBusy = false;
            InvalidateLocalPriceCursor();
        }
    }

    private void ToggleContractsPanel()
    {
        SelectedResultsWorkspace = ResultsWorkspace.Search;
        IsContractsPanelOpen = !IsContractsPanelOpen;
    }

    private void OpenMaintenanceForIssue(string issueKey)
    {
        if (_openedMaintenanceIssues.Add(issueKey))
        {
            IsMaintenancePanelOpen = true;
        }
    }

    private void OpenSelectedContractCache()
    {
        if (SelectedContract is null)
        {
            return;
        }

        SelectedResultsWorkspace = ResultsWorkspace.Search;
        IsContractsPanelOpen = true;
        ContractPanelViewIndex = 1;
    }

    private void QueueSelectedContractCacheLoad()
    {
        CancelSelectedContractCacheLoad(clearRows: false);
        if (!IsContractsPanelOpen || ContractPanelViewIndex != 1 || SelectedContract is null)
        {
            return;
        }

        _selectedContractCacheCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            _startupCancellation.Token);
        var generation = Interlocked.Increment(ref _selectedContractCacheGeneration);
        _ = LoadSelectedContractCacheAsync(generation, _selectedContractCacheCancellation.Token);
    }

    private void CancelSelectedContractCacheLoad(bool clearRows)
    {
        Interlocked.Increment(ref _selectedContractCacheGeneration);
        _selectedContractCacheCancellation?.Cancel();
        _selectedContractCacheCancellation?.Dispose();
        _selectedContractCacheCancellation = null;
        if (clearRows)
        {
            ContractItemRows.Clear();
            ItemSummary = SelectedContract is null
                ? "Selecione uma contratação."
                : "Abra a visão de cache para consultar os itens desta contratação.";
        }
    }

    private async Task LoadSelectedContractCacheAsync(
        int generation,
        CancellationToken cancellationToken)
    {
        _calibrationCancellation?.Cancel();
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(150), cancellationToken).ConfigureAwait(true);
            var contract = SelectedContract;
            if (contract is null)
            {
                ContractItemRows.Clear();
                ItemSummary = "Selecione uma contratação.";
                return;
            }

            var rows = await _repository.GetItemDisplayRowsAsync(contract.PncpId, cancellationToken)
                .ConfigureAwait(true);
            if (generation != Volatile.Read(ref _selectedContractCacheGeneration) ||
                !IsContractsPanelOpen || ContractPanelViewIndex != 1 ||
                !string.Equals(SelectedContract?.PncpId, contract.PncpId, StringComparison.Ordinal))
            {
                return;
            }

            ContractItemRows.ReplaceAll(rows);
            ItemSummary = rows.Count == 0
                ? "Itens ainda não estão no cache permanente."
                : $"{rows.Count:N0} linha(s) no cache permanente.";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Uma seleção mais recente substituiu esta leitura.
        }
        catch (Exception exception)
        {
            ItemSummary = $"Não foi possível ler o cache: {exception.Message}";
        }
    }

    private async Task RefreshContractItemRowsAsync(CancellationToken cancellationToken = default)
    {
        var contract = SelectedContract;
        if (contract is null)
        {
            ContractItemRows.Clear();
            return;
        }

        var rows = await _repository.GetItemDisplayRowsAsync(contract.PncpId, cancellationToken)
            .ConfigureAwait(true);
        if (!string.Equals(SelectedContract?.PncpId, contract.PncpId, StringComparison.Ordinal))
        {
            return;
        }

        ContractItemRows.ReplaceAll(rows);
    }

    private async Task RefreshDatasetSummaryAsync(CancellationToken cancellationToken = default)
    {
        var state = await Task.Run(() => _repository.GetDatasetStateAsync(cancellationToken), cancellationToken).ConfigureAwait(true);
        var databasePath = Path.Combine(_dataFolder, "pncpking.db");
        var databaseBytes = GetFileLength(databasePath) + GetFileLength(databasePath + "-wal");
        DatasetSummary = state.LastSuccessfulSync is null
            ? state.ContractCount == 0
                ? $"Índice vazio | Banco: {FormatBytes(databaseBytes)} | Pasta: {_dataFolder}"
                : $"Carga parcial: {state.ContractCount:N0} contratações prontas para retomar | " +
                  $"Banco: {FormatBytes(databaseBytes)} | Pasta: {_dataFolder}"
            : $"{state.ContractCount:N0} contratações | {state.StartDate:dd/MM/yyyy}-{state.EndDate:dd/MM/yyyy} | " +
              $"Atualizado em {state.LastSuccessfulSync:dd/MM/yyyy HH:mm} | " +
              $"{state.CachedItemCount:N0} itens e {state.CachedResultCount:N0} resultados permanentes | " +
              $"Banco: {FormatBytes(databaseBytes)}";
        if (state.LastSuccessfulSync is null)
        {
            OpenMaintenanceForIssue("first-load");
        }
    }

    private static long GetFileLength(string path)
    {
        try
        {
            return File.Exists(path) ? new FileInfo(path).Length : 0;
        }
        catch (IOException)
        {
            return 0;
        }
        catch (UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private async Task RefreshCoverageAsync(CancellationToken cancellationToken = default)
    {
        var end = DateOnly.FromDateTime(DateTime.Today);
        var start = DataWindow.Start(end);
        IReadOnlyList<CoverageDay> stored = _repository is ICoverageRepository coverageRepository
            ? await Task.Run(() => coverageRepository.GetCoverageDaysAsync(start, end, cancellationToken), cancellationToken).ConfigureAwait(true)
            : [];
        var byDate = stored.ToDictionary(day => day.Date);
        var displayDays = new List<CoverageDay>(end.DayNumber - start.DayNumber + 1);
        for (var date = start; date <= end; date = date.AddDays(1))
        {
            displayDays.Add(byDate.TryGetValue(date, out var day)
                ? day
                : new CoverageDay
                {
                    Date = date,
                    Status = CoverageStatus.Missing,
                    ExpectedModalities = 0,
                    CompletedModalities = 0
                });
        }

        CoverageDays.ReplaceAll(displayDays);

        var complete = CoverageDays.Count(day => day.IsComplete);
        CoverageSummary = new CoverageSummary(CoverageDays, complete, CoverageDays.Count).Display;
        UpdateManualUpdateProgress();
    }

    private Task ExportBackupAsync() => ExportBackupAsync(null);

    private async Task ExportBackupAsync(BackupProfile? requestedProfile)
    {
        var profile = requestedProfile ?? BackupProfile.Compact;
        if (requestedProfile is null)
        {
            var profileChoice = MessageBox.Show(
                "Escolha o perfil do backup:\n\n" +
                "SIM — Completo: inclui contratações, itens, preços, snapshots e checkpoints. " +
                "Você escolherá se leva as cotações.\n\n" +
                "NÃO — Compacto: preserva os dados permanentes, mas itens e preços reconstruíveis precisarão ser carregados novamente.\n\n" +
                "CANCELAR — não exportar.",
                "Perfil do backup .pncpking",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Question,
                MessageBoxResult.Yes);
            if (profileChoice == MessageBoxResult.Cancel)
            {
                return;
            }


            if (profileChoice == MessageBoxResult.Yes)
            {
                var quotationsChoice = MessageBox.Show(
                    "O backup completo deve incluir as cotações?\n\n" +
                    "SIM — Completo com cotações, para recuperação dos seus dados.\n\n" +
                    "NÃO — Completo sem cotações, para substituir os preços de outro PC preservando as cotações dele.\n\n" +
                    "CANCELAR — não exportar.",
                    "Cotações no backup completo",
                    MessageBoxButton.YesNoCancel,
                    MessageBoxImage.Question,
                    MessageBoxResult.Yes);
                if (quotationsChoice == MessageBoxResult.Cancel) return;
                profile = quotationsChoice == MessageBoxResult.Yes
                    ? BackupProfile.Full
                    : BackupProfile.FullWithoutQuotations;
            }

        }
        var dialog = new SaveFileDialog
        {
            Title = profile == BackupProfile.PricesPreservingLocalData ? "Exportar base completa de preços" : "Exportar backup do PNCP King",
            Filter = "Backup PNCP King (*.pncpking)|*.pncpking",
            DefaultExt = ".pncpking",
            FileName = profile == BackupProfile.PricesPreservingLocalData
                ? $"PNCPKing-base-precos-{DateTime.Today:yyyyMMdd}.pncpking"
                : profile == BackupProfile.FullWithoutQuotations
                ? $"PNCPKing-sem-cotacoes-{DateTime.Today:yyyyMMdd}.pncpking"
                : $"PNCPKing-{DateTime.Today:yyyyMMdd}.pncpking"
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        BackupExportInspection inspection;
        try
        {
            StatusText = "Calculando o espaço necessário para o backup…";
            inspection = await _backupService.InspectExportAsync(dialog.FileName, profile)
                .ConfigureAwait(true);
        }
        catch (Exception exception)
        {
            await DiagnosticEmailDialog.ReportAsync(_diagnosticLog, "backup-export",
                "Falha na prévia da exportação.", exception, "Exportar backup");
            return;
        }

        if (inspection.ExceedsDestinationFileLimit)
        {
            MessageBox.Show(
                "A unidade de destino usa FAT32 e este backup pode ultrapassar 4 GiB. " +
                "Escolha uma unidade NTFS ou exFAT.",
                "Destino incompatível",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var spaceSummary = inspection.SharesStagingAndDestinationVolume
            ? $"Unidade compartilhada ({inspection.DestinationVolumeRoot}): " +
              $"{FormatBytes(inspection.DestinationAvailableBytes)} livres / " +
              $"{FormatBytes(inspection.DestinationRequiredBytes)} necessários"
            : $"Staging ({inspection.StagingVolumeRoot}): " +
              $"{FormatBytes(inspection.StagingAvailableBytes)} livres / " +
              $"{FormatBytes(inspection.StagingRequiredBytes)} necessários\n" +
              $"Destino ({inspection.DestinationVolumeRoot}): " +
              $"{FormatBytes(inspection.DestinationAvailableBytes)} livres / " +
              $"{FormatBytes(inspection.DestinationRequiredBytes)} necessários";

        if (!inspection.HasEnoughSpace)
        {
            MessageBox.Show(
                "Não há espaço livre suficiente para criar o backup com segurança.\n\n" +
                spaceSummary,
                "Espaço insuficiente",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var profileLabel = profile switch
        {
            BackupProfile.PricesPreservingLocalData => "Base completa de preços, preservando os dados locais do destino",
            BackupProfile.Full => "Completo com cotações",
            BackupProfile.FullWithoutQuotations => "Completo sem cotações",
            _ => "Compacto — itens/preços serão reconstruídos"
        };
        if (MessageBox.Show(
                "PRÉVIA DO BACKUP\n\n" +
                $"Perfil: {profileLabel}\n" +
                $"Contratações: {inspection.ContractCount:N0}\n" +
                $"Itens: {inspection.ItemCount:N0}\n" +
                $"Resultados homologados: {inspection.ResultCount:N0}\n" +
                $"Banco descompactado: {FormatBytes(inspection.DatabaseBytes)}\n" +
                $"Evidências: {FormatBytes(inspection.EvidenceBytes)}\n" +
                $"{spaceSummary}\n\n" +
                "O snapshot será submetido ao PRAGMA integrity_check integral antes de ser gravado. Continuar?",
                "Confirmar exportação",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            StatusText = "Exportação cancelada antes do snapshot.";
            return;
        }

        _contractSearchCancellation?.Cancel();
        _contractCountCancellation?.Cancel();
        _selectedContractCacheCancellation?.Cancel();
        StopItemSearch();
        _maintenanceTimer.Stop();
        using var backgroundSuppression = _requestScheduler.SuppressBackgroundRequests();
        _priceCacheService.PauseForVisibleActivity();
        try
        {
            await RunFileOperationAsync(async cancellationToken =>
            {
                BackupExportStage? lastLoggedStage = null;
                var lastLoggedBucket = -1;
                var exportProgress = new Progress<BackupExportProgress>(item =>
                {
                    OperationProgress = item.Percentage;
                    IsFileOperationIndeterminate = item.IsIndeterminate;
                    CanCancelFileOperation = item.CanCancel;
                    FileOperationProgressText = item.Message;
                    StatusText = item.Message;
                    var bucket = (int)(item.Percentage / 10d);
                    if (lastLoggedStage != item.Stage || bucket != lastLoggedBucket)
                    {
                        _diagnosticLog.Info(
                            "backup-export",
                            $"fase={item.Stage}; progresso={item.Percentage:N1}%; " +
                            $"bytes={item.BytesProcessed}/{item.TotalBytes}; mensagem={item.Message}");
                        lastLoggedStage = item.Stage;
                        lastLoggedBucket = bucket;
                    }
                });
                _diagnosticLog.Info(
                    "backup-export",
                    $"Exportação iniciada. perfil={profile}; destino={dialog.FileName}");
                await Task.Run(
                        () => _backupService.ExportAsync(
                            dialog.FileName,
                            profile,
                            exportProgress,
                            cancellationToken),
                        cancellationToken)
                    .ConfigureAwait(true);
                OperationProgress = 100;
                IsFileOperationIndeterminate = false;
                FileOperationProgressText = "Backup concluído.";
                _diagnosticLog.Info(
                    "backup-export",
                    $"Exportação concluída. perfil={profile}; destino={dialog.FileName}");
                StatusText = $"Backup {profile.ToString().ToLowerInvariant()} criado em {dialog.FileName}";
            }).ConfigureAwait(true);
        }
        finally
        {
            _priceCacheService.ResumeAfterVisibleActivity();
            if (!_disposed)
            {
                _maintenanceTimer.Start();
            }
        }
    }

    private Task ImportBackupAsync() => ImportBackupAsync(false);

    private async Task ImportBackupAsync(bool pricesOnly, string? sourcePath = null)
    {
        if (sourcePath is null)
        {
            var dialog = new OpenFileDialog
            {
                Title = pricesOnly ? "Importar base completa de preços" : "Importar backup do PNCP King",
                Filter = "Backup PNCP King (*.pncpking)|*.pncpking",
                CheckFileExists = true
            };
            if (dialog.ShowDialog() != true)
            {
                return;
            }
            sourcePath = dialog.FileName;
        }

        BackupInspection inspection;
        try
        {
            StatusText = "Inspecionando o backup e o espaço disponível…";
            inspection = await Task.Run(() => _backupService.InspectAsync(sourcePath))
                .ConfigureAwait(true);
            _diagnosticLog.Info(
                "backup-import",
                $"Backup inspecionado. arquivo={inspection.SourcePath}; esquema={inspection.SchemaVersion}; " +
                $"arquivo_bytes={inspection.ArchiveBytes}; banco_bytes={inspection.DatabaseBytes}; " +
                $"temporario_livre={inspection.TemporaryAvailableBytes}; dados_livre={inspection.DataAvailableBytes}.");
        }
        catch (Exception exception)
        {
            await DiagnosticEmailDialog.ReportAsync(_diagnosticLog, "backup-import",
                "Falha ao inspecionar o backup.", exception, "Importar backup");
            return;
        }

        if (!inspection.HasEnoughSpace)
        {
            var spaceMessage =
                "Não há espaço livre suficiente para uma importação recuperável.\n\n" +
                $"Banco descompactado: {FormatBytes(inspection.DatabaseBytes)}\n" +
                $"Staging ao lado do banco ({inspection.StagingRoot}): " +
                $"{FormatBytes(inspection.StagingAvailableBytes)} livres / " +
                $"{FormatBytes(inspection.StagingRequiredBytes)} necessários\n\n" +
                "Libere espaço e tente novamente; nenhum banco foi alterado.";
            _diagnosticLog.Warning("backup-import", spaceMessage.ReplaceLineEndings(" | "));
            MessageBox.Show(
                spaceMessage,
                "Espaço insuficiente",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var preservesLocalData = inspection.Profile is BackupProfile.FullWithoutQuotations or BackupProfile.PricesPreservingLocalData;
        if (pricesOnly && !preservesLocalData)
        {
            MessageBox.Show(
                "Este arquivo inclui cotações e é um backup de recuperação. " +
                "Exporte novamente com o perfil Completo sem cotações no PC de origem.",
                "Arquivo incompatível", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (preservesLocalData && !CanTransferPriceDatabase)
        {
            MessageBox.Show(
                "Conclua ou pause as operações em andamento e feche as janelas de item da cotação e de avaliação do PC antes de importar.",
                "Aguarde as operações locais", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var profile = inspection.Profile switch
        {
            BackupProfile.PricesPreservingLocalData => "Base completa de preços, preservando os dados locais do destino",
            BackupProfile.Full => "Completo com cotações",
            BackupProfile.FullWithoutQuotations => "Completo sem cotações — preserva as cotações deste PC",
            BackupProfile.Compact => "Compacto com cotações",
            _ => "Legado"
        };
        if (MessageBox.Show(
                (preservesLocalData ? "IMPORTAR BASE COMPLETA DE PREÇOS\n\n" : "IMPORTAR BACKUP VALIDADO\n\n") +
                $"Arquivo: {FormatBytes(inspection.ArchiveBytes)}\n" +
                $"Banco descompactado: {FormatBytes(inspection.DatabaseBytes)}\n" +
                $"Esquema: {inspection.SchemaVersion} → {SqliteContractRepository.CurrentSchemaVersion}\n" +
                $"Perfil: {profile}\n" +
                $"Contratações: {inspection.ContractCount:N0}\n" +
                $"Itens: {inspection.ItemCount:N0}\n" +
                $"Resultados homologados: {inspection.ResultCount:N0}\n" +
                $"Evidências: {inspection.EvidenceCount:N0} ({FormatBytes(inspection.EvidenceBytes)})\n" +
                $"Staging: {inspection.StagingRoot}\n" +
                $"Espaço necessário: {FormatBytes(inspection.StagingRequiredBytes)}\n\n" +
                (preservesLocalData
                    ? "Cotações, cestas, evidências e configurações deste PC serão preservadas. Toda a base pública de preços será substituída pelo arquivo selecionado, sem comparação ou mesclagem. Preços exclusivos deste PC sairão da base ativa; referências já salvas nas cotações continuarão preservadas. Use uma exportação atualizada da origem.\n\n"
                    : string.Empty) +
                "A operação pode levar vários minutos em computadores lentos. O progresso será mostrado e " +
                "a base atual será preservada por renomeação, sem uma cópia física adicional. " +
                "Não encerre o programa durante a instalação final. Continuar?",
                "Confirmar importação",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            StatusText = "Importação cancelada antes de alterar o banco.";
            return;
        }

        _contractSearchCancellation?.Cancel();
        _contractCountCancellation?.Cancel();
        _selectedContractCacheCancellation?.Cancel();
        StopItemSearch();
        _maintenanceTimer.Stop();
        var refreshPriceSearch = false;
        var backgroundSuppression = _requestScheduler.SuppressBackgroundRequests();
        try
        {
            _priceCacheService.PauseForVisibleActivity();
            await RunFileOperationAsync(async cancellationToken =>
            {
                BackupImportStage? lastLoggedStage = null;
                var lastLoggedBucket = -1;
                var importProgress = new Progress<BackupImportProgress>(item =>
                {
                    OperationProgress = item.Percentage;
                    IsFileOperationIndeterminate = item.IsIndeterminate;
                    CanCancelFileOperation = item.CanCancel;
                    FileOperationProgressText = item.Message;
                    StatusText = item.Message;
                    var bucket = (int)(item.Percentage / 10d);
                    if (lastLoggedStage != item.Stage || bucket != lastLoggedBucket)
                    {
                        _diagnosticLog.Info(
                            "backup-import",
                            $"fase={item.Stage}; progresso={item.Percentage:N1}%; " +
                            $"bytes={item.BytesProcessed}/{item.TotalBytes}; mensagem={item.Message}");
                        lastLoggedStage = item.Stage;
                        lastLoggedBucket = bucket;
                    }
                });
                _diagnosticLog.Info("backup-import", "Importação autorizada pelo usuário e iniciada.");
                var recovery = await Task.Run(
                        () => _backupService.ImportAsync(
                            sourcePath,
                            importProgress,
                            cancellationToken),
                        cancellationToken)
                    .ConfigureAwait(true);
                _diagnosticLog.Info(
                    "backup-import",
                    $"Importação concluída. banco_anterior={recovery}");
                if (!preservesLocalData)
                {
                    _calibrationService.Connections.ResetCalibration();
                    _calibrationWindow?.Close();
                    await SaveCalibrationAsync(null).ConfigureAwait(true);
                }
                StatusText = string.IsNullOrEmpty(recovery)
                    ? "Backup importado; não havia uma base anterior para preservar."
                    : $"Backup importado. Base anterior preservada em {recovery}";
                FileOperationProgressText = "Importação concluída; atualizando a tela…";
                IsFileOperationIndeterminate = false;
                Preflight = null;
                await RefreshDatasetSummaryAsync().ConfigureAwait(true);
                await RefreshCoverageAsync().ConfigureAwait(true);
                await RefreshPriceCacheProgressAsync().ConfigureAwait(true);
                if (preservesLocalData)
                    refreshPriceSearch = true;
                else
                    await SearchAsync(resetSession: true, restartPriceSession: true).ConfigureAwait(true);
            }).ConfigureAwait(true);
        }
        finally
        {
            backgroundSuppression.Dispose();
            _priceCacheService.ResumeAfterVisibleActivity();
            if (!_disposed)
            {
                _maintenanceTimer.Start();
            }
        }

        // The database is ready. Refresh one local page outside the import lock.
        if (refreshPriceSearch && !_disposed)
            await SearchAsync(resetSession: true, restartPriceSession: true, loadAllLocalPrices: false)
                .ConfigureAwait(true);
    }

    private async Task ToggleDesktopShortcutAsync()
    {
        var enabled = !IsDesktopShortcutEnabled;
        var updatedSettings = await _settingsService.UpdateAsync(settings => settings with
        {
            SettingsVersion = Math.Max(AppSettings.CurrentVersion, settings.SettingsVersion),
            DesktopShortcutEnabled = enabled
        }).ConfigureAwait(true);

        IsDesktopShortcutEnabled = updatedSettings.EffectiveDesktopShortcutEnabled;
        try
        {
            _desktopShortcutService.Apply(IsDesktopShortcutEnabled);
        }
        catch (Exception exception) when (!AsyncCommandRuntime.IsCritical(exception))
        {
            throw new InvalidOperationException(
                "A preferência do atalho foi salva, mas o Windows não conseguiu aplicá-la. " +
                "O PNCP King tentará novamente na próxima abertura.",
                exception);
        }

        StatusText = IsDesktopShortcutEnabled
            ? "Atalho do PNCP King criado ou atualizado na área de trabalho."
            : "Atalho do PNCP King removido da área de trabalho.";
    }

    private async Task ClearCacheAsync()
    {
        var size = await Task.Run(() => _repository.GetCacheSizeBytesAsync()).ConfigureAwait(true);
        if (MessageBox.Show(
                $"Limpar {FormatBytes(size)} do cache permanente de itens e resultados? O índice de contratações será preservado.",
                "Limpar cache",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }

        await RunFileOperationAsync(async cancellationToken =>
        {
            await Task.Run(
                    () => _repository.ClearItemCacheAsync(cancellationToken),
                    cancellationToken)
                .ConfigureAwait(true);
            ContractItemRows.Clear();
            ItemSummary = "Cache permanente removido.";
            await RefreshDatasetSummaryAsync().ConfigureAwait(true);
            StatusText = "Cache permanente limpo; preços temporários da pesquisa atual não foram alterados.";
        }).ConfigureAwait(true);
    }

    private async Task ClearBackupRecoveriesAsync()
    {
        var recoveries = _backupService.GetRecoveryBackups();
        if (recoveries.Count == 0)
        {
            MessageBox.Show(
                "Não há bases anteriores de importação para excluir.",
                "Limpeza",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var totalBytes = recoveries.Aggregate(0L, (total, recovery) =>
            total > long.MaxValue - recovery.Bytes ? long.MaxValue : total + recovery.Bytes);
        if (MessageBox.Show(
                $"Excluir {recoveries.Count:N0} base(s) anterior(es) de importação, " +
                $"ocupando {FormatBytes(totalBytes)}?\n\n" +
                "Somente arquivos de recuperação do banco atual serão removidos. " +
                "A exclusão não poderá ser desfeita.",
                "Excluir bases anteriores",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        await RunFileOperationAsync(_ =>
        {
            var deleted = _backupService.DeleteRecoveryBackups();
            OperationProgress = 100;
            FileOperationProgressText = "Limpeza de bases anteriores concluída.";
            StatusText = $"{deleted.Count:N0} base(s) anterior(es) excluída(s); " +
                         $"{FormatBytes(deleted.Bytes)} liberados.";
            return Task.CompletedTask;
        }).ConfigureAwait(true);
    }

    private async Task RunFileOperationAsync(Func<CancellationToken, Task> action)
    {
        if (IsFileBusy)
        {
            return;
        }

        IsFileBusy = true;
        OperationProgress = 0;
        IsFileOperationIndeterminate = false;
        CanCancelFileOperation = true;
        FileOperationProgressText = "Preparando operação de arquivo…";
        using var cancellation = new CancellationTokenSource();
        _fileOperationCancellation = cancellation;
        NotifyCommands();
        try
        {
            await action(cancellation.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            StatusText = "Operação de arquivo cancelada; os dados ativos não foram alterados.";
            FileOperationProgressText = "Operação de arquivo cancelada.";
        }
        catch (Exception exception)
        {
            StatusText = $"Falha: {exception.Message}";
            await DiagnosticEmailDialog.ReportAsync(_diagnosticLog, "file-operation",
                "Falha em operação de arquivo.", exception, "PNCP King");
        }
        finally
        {
            _fileOperationCancellation = null;
            CanCancelFileOperation = false;
            IsFileOperationIndeterminate = false;
            IsFileBusy = false;
            _ = EnsureContractResultsAsync();
            NotifyCommands();
        }
    }

    private Task SendLastDiagnosticErrorAsync()
    {
        if (_diagnosticLog.LastError is { } incident)
            return DiagnosticEmailDialog.OfferAsync(_diagnosticLog, incident.Split(Environment.NewLine, 2)[0], incident);
        MessageBox.Show("Ainda não há erro registrado nesta sessão.", "Diagnóstico");
        return Task.CompletedTask;
    }

    private async Task OpenDiagnosticLogsAsync()
    {
        try
        {
            Directory.CreateDirectory(_diagnosticLog.DirectoryPath);
            Process.Start(new ProcessStartInfo
            {
                FileName = _diagnosticLog.DirectoryPath,
                UseShellExecute = true
            });
            StatusText = $"Pasta de logs aberta: {_diagnosticLog.DirectoryPath}";
        }
        catch (Exception exception)
        {
            await DiagnosticEmailDialog.ReportAsync(_diagnosticLog, "diagnostics",
                "Não foi possível abrir a pasta de logs.", exception, "Logs de diagnóstico");
        }
    }

    private async Task ExportPerformanceReportAsync()
    {
        var dialog = new SaveFileDialog
        {
            Title = "Exportar relatório de desempenho",
            Filter = "Relatório JSON (*.json)|*.json",
            DefaultExt = ".json",
            FileName = $"PNCPKing-performance-{DateTime.Now:yyyyMMdd-HHmmss}.json"
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        IsFileBusy = true;
        try
        {
            await _performanceTelemetry.ExportAsync(dialog.FileName).ConfigureAwait(true);
            StatusText = $"Relatórios JSON e TXT exportados ao lado de {dialog.FileName}.";
        }
        catch (Exception exception)
        {
            await DiagnosticEmailDialog.ReportAsync(_diagnosticLog, "performance",
                "Não foi possível exportar o relatório.", exception, "Relatório de desempenho");
        }
        finally
        {
            IsFileBusy = false;
        }
    }

    private async Task ComparePerformanceReportAsync()
    {
        var baselineDialog = new OpenFileDialog
        {
            Title = "Selecionar o relatório-base (antes)",
            Filter = "Relatório JSON (*.json)|*.json",
            CheckFileExists = true
        };
        if (baselineDialog.ShowDialog() != true)
        {
            return;
        }

        var outputDialog = new SaveFileDialog
        {
            Title = "Salvar comparação de desempenho",
            Filter = "Relatório JSON (*.json)|*.json",
            DefaultExt = ".json",
            FileName = $"PNCPKing-performance-comparison-{DateTime.Now:yyyyMMdd-HHmmss}.json"
        };
        if (outputDialog.ShowDialog() != true)
        {
            return;
        }

        IsFileBusy = true;
        try
        {
            await _performanceTelemetry.ExportAsync(
                    outputDialog.FileName,
                    baselineDialog.FileName)
                .ConfigureAwait(true);
            StatusText = "Comparação antes × depois exportada em JSON e TXT.";
        }
        catch (Exception exception)
        {
            await DiagnosticEmailDialog.ReportAsync(_diagnosticLog, "performance",
                "Não foi possível comparar os relatórios.", exception, "Comparar desempenho");
        }
        finally
        {
            IsFileBusy = false;
        }
    }

    private void OpenContract(ContractRecord? contract)
    {
        if (contract is null)
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = contract.PortalUri.AbsoluteUri,
                UseShellExecute = true
            });
        }
        catch (Exception exception)
        {
            StatusText = $"Não foi possível abrir a contratação no navegador: {exception.Message}";
        }
    }

    private Task AccessDocumentsAsync(ContractRecord? contract) =>
        contract is null
            ? Task.CompletedTask
            : AccessDocumentsAsync(PncpContractKey.FromContract(contract));

    private Task AccessItemDocumentsAsync(ItemSearchDisplayRow? row) =>
        row is null
            ? Task.CompletedTask
            : AccessDocumentsAsync(
                PncpContractKey.FromContract(row.Contract),
                row.Item.Description);

    private async Task AccessDocumentsAsync(
        PncpContractKey contract,
        string? suggestedReference = null)
    {
        if (IsDocumentBusy)
        {
            return;
        }

        var accessWindow = new Views.DocumentAccessWindow(suggestedReference)
        {
            Owner = Application.Current.MainWindow
        };
        if (accessWindow.ShowDialog() != true)
        {
            return;
        }

        var downloadsFolder = GetDownloadsFolder();
        Directory.CreateDirectory(downloadsFolder);
        var relevantPages = accessWindow.SelectedMode == Views.DocumentAccessMode.RelevantPages;
        var fileSuffix = relevantPages ? "paginas_relevantes" : "documentos";
        var destinationPath = GetUniqueFilePath(
            Path.Combine(
                downloadsFolder,
                $"PNCPKing_{SanitizeFileName(contract.PncpId)}_{fileSuffix}.pdf"));

        IsDocumentBusy = true;
        _documentCancellation = new CancellationTokenSource();
        DocumentProgress = 0;
        DocumentProgressText = relevantPages
            ? "Documentos: procurando páginas relevantes…"
            : "Documentos: iniciando…";
        try
        {
            string outputPath;
            string heading;
            string summary;
            IReadOnlyList<string> warnings;
            if (relevantPages)
            {
                var result = await _relevantPageService.CreateAsync(
                    contract,
                    accessWindow.Expressions,
                    destinationPath,
                    CreateDocumentProgress(),
                    _documentCancellation.Token).ConfigureAwait(true);
                if (string.IsNullOrWhiteSpace(result.OutputPath))
                {
                    var warning = result.Warnings.Count == 0
                        ? "Nenhuma página relevante foi encontrada."
                        : string.Join("\n", result.Warnings.Take(8));
                    MessageBox.Show(
                        warning,
                        "Páginas relevantes",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                    DocumentProgressText = "Documentos: nenhuma página relevante encontrada";
                    return;
                }

                outputPath = result.OutputPath;
                heading = "Páginas relevantes concluídas";
                var foundExpressions = result.Expressions
                    .Where(expression => expression.OccurrenceCount > 0)
                    .ToArray();
                summary =
                    $"Expressões pesquisadas: {string.Join("; ", result.Expressions.Select(expression => expression.Expression))}\n" +
                    $"Expressões encontradas: {string.Join("; ", foundExpressions.Select(expression => expression.Expression))}\n" +
                    $"{foundExpressions.Length:N0} de {result.Expressions.Count:N0} expressão(ões); " +
                    $"{result.MatchedPageCount:N0} página(s) única(s), " +
                    $"{result.OccurrenceCount:N0} ocorrência(s) " +
                    $"em {result.MatchedPdfCount:N0} PDF(s); " +
                    $"{result.Bundle.DownloadedFiles:N0} arquivo(s) baixado(s) e " +
                    $"{result.Bundle.ReusedFiles:N0} reutilizado(s) do cache.";
                warnings = result.Warnings;
                DocumentProgressText =
                    $"Documentos: {result.MatchedPageCount:N0} página(s) relevante(s), " +
                    $"{result.OccurrenceCount:N0} ocorrência(s)";
            }
            else
            {
                var result = await _documentService.CreateConsolidatedPdfAsync(
                    contract,
                    destinationPath,
                    CreateDocumentProgress(),
                    _documentCancellation.Token).ConfigureAwait(true);
                if (result.Pdfs.Count == 0 || string.IsNullOrWhiteSpace(result.ConsolidatedPath))
                {
                    var warning = result.Warnings.Count == 0
                        ? "A contratação não possui arquivos PDF ativos."
                        : string.Join("\n", result.Warnings.Take(8));
                    MessageBox.Show(
                        warning,
                        "Documentos PNCP",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                    DocumentProgressText = "Documentos: nenhum PDF disponível";
                    return;
                }

                outputPath = result.ConsolidatedPath;
                heading = "PDF consolidado concluído";
                summary =
                    $"{result.Pdfs.Count:N0} PDF(s) reunido(s); {result.DownloadedFiles:N0} " +
                    $"arquivo(s) baixado(s) e {result.ReusedFiles:N0} reutilizado(s) do cache.";
                warnings = result.Warnings;
                DocumentProgressText =
                    $"Documentos: {result.Pdfs.Count:N0} PDF(s), {result.DownloadedFiles:N0} baixado(s), " +
                    $"{result.ReusedFiles:N0} reutilizado(s)";
            }

            DocumentProgress = 100;
            var resultWindow = new Views.DocumentResultWindow(outputPath, heading, summary, warnings)
            {
                Owner = Application.Current.MainWindow
            };
            resultWindow.ShowDialog();
            if (resultWindow.SelectedAction == Views.DocumentResultAction.OpenPdf)
            {
                OpenWithWindowsShell(outputPath);
            }
            else if (resultWindow.SelectedAction == Views.DocumentResultAction.OpenFolder)
            {
                OpenWithWindowsShell(Path.GetDirectoryName(outputPath) ?? downloadsFolder);
            }
        }
        catch (OperationCanceledException)
        {
            DocumentProgressText = "Documentos: operação cancelada";
            StatusText = "Processamento de documentos cancelado; o cache concluído foi preservado.";
        }
        catch (Exception exception)
        {
            DocumentProgressText = "Documentos: falha";
            await DiagnosticEmailDialog.ShowErrorAsync(exception, exception.Message, "Documentos PNCP");
        }
        finally
        {
            _documentCancellation.Dispose();
            _documentCancellation = null;
            IsDocumentBusy = false;
            NotifyCommands();
        }
    }

    private async Task ClearDocumentCacheAsync()
    {
        if (MessageBox.Show(
                "Limpar o cache de documentos, PDFs extraídos e índices de texto?\n\n" +
                "O banco de dados, as planilhas, os relatórios e os PDFs consolidados em Downloads serão preservados.",
                "Limpar cache de documentos",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }

        IsDocumentBusy = true;
        _documentCancellation = new CancellationTokenSource();
        DocumentProgressText = "Documentos: limpando cache…";
        try
        {
            var removedBytes = await _documentService.ClearCacheAsync(_documentCancellation.Token).ConfigureAwait(true);
            DocumentProgress = 0;
            DocumentProgressText = $"Documentos: cache limpo ({FormatBytes(removedBytes)})";
            StatusText = "Cache de documentos limpo; o cache permanente do banco não foi alterado.";
        }
        catch (OperationCanceledException)
        {
            DocumentProgressText = "Documentos: limpeza cancelada";
        }
        catch (Exception exception)
        {
            DocumentProgressText = "Documentos: falha ao limpar o cache";
            await DiagnosticEmailDialog.ShowErrorAsync(exception, exception.Message, "Limpar cache de documentos");
        }
        finally
        {
            _documentCancellation.Dispose();
            _documentCancellation = null;
            IsDocumentBusy = false;
            NotifyCommands();
        }
    }

    private IProgress<DocumentProcessingProgress> CreateDocumentProgress() =>
        new Progress<DocumentProcessingProgress>(progress =>
        {
            DocumentProgress = progress.Total <= 0
                ? 0
                : progress.Completed * 100d / progress.Total;
            DocumentProgressText = $"Documentos: {progress.Message}";
        });

    private static string GetUniqueFilePath(string desiredPath)
    {
        if (!File.Exists(desiredPath))
        {
            return desiredPath;
        }

        var directory = Path.GetDirectoryName(desiredPath) ?? string.Empty;
        var stem = Path.GetFileNameWithoutExtension(desiredPath);
        var extension = Path.GetExtension(desiredPath);
        for (var suffix = 2; suffix < int.MaxValue; suffix++)
        {
            var candidate = Path.Combine(directory, $"{stem}_{suffix}{extension}");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new IOException("Não foi possível reservar um nome para o PDF consolidado.");
    }

    private static string GetDownloadsFolder()
    {
        if (OperatingSystem.IsWindows())
        {
            const string shellFolders =
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders";
            const string downloadsFolderId = "{374DE290-123F-4565-9164-39C4925E467B}";
            if (Registry.GetValue(shellFolders, downloadsFolderId, null) is string configured &&
                !string.IsNullOrWhiteSpace(configured))
            {
                return Environment.ExpandEnvironmentVariables(configured);
            }
        }

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return string.IsNullOrWhiteSpace(userProfile)
            ? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
            : Path.Combine(userProfile, "Downloads");
    }

    private static void OpenWithWindowsShell(string path) =>
        Process.Start(new ProcessStartInfo
        {
            FileName = path,
            UseShellExecute = true
        });

    private void TogglePause()
    {
        _indexPausedByUser = !IsIndexPaused;
        _indexPausedForVisibleActivity = false;
        _visibleIdleResumeCancellation?.Cancel();
        ApplyIndexPauseState();
        StatusText = IsIndexPaused
            ? "Pausa solicitada; a requisição atual terminará antes de o índice parar. Use Continuar para retomar."
            : "Sincronização retomada.";
        _diagnosticLog.Info("manual-update", IsIndexPaused ? "Pausa solicitada pelo usuário." :
            "Retomada solicitada pelo usuário.");
    }

    private void ApplyIndexPauseState()
    {
        var paused = _indexPausedByUser || _indexPausedForVisibleActivity || _indexPausedForMemoryPressure;
        if (paused)
        {
            _syncService.Pause();
            _priceCacheService.Pause();
            _nationalPriceIndexService.Pause();
        }
        else
        {
            _syncService.Resume();
            _priceCacheService.Resume();
            _nationalPriceIndexService.Resume();
        }

        IsIndexPaused = paused;
        OnPropertyChanged(nameof(PauseIndexButtonText));
        NotifyCommands();
    }

    private void SetItemSearchActive(bool value)
    {
        if (_isItemSearchActive == value)
        {
            return;
        }

        _isItemSearchActive = value;
        OnPropertyChanged(nameof(PriceActivityText));
        NotifyCommands();
    }

    private void SetPriceBusy(bool value, bool usesNetwork)
    {
        if (value && usesNetwork)
        {
            _backgroundCacheSuppression ??= _requestScheduler.SuppressBackgroundRequests();
        }
        else if (!value)
        {
            _backgroundCacheSuppression?.Dispose();
            _backgroundCacheSuppression = null;
        }

        _priceOperationUsesNetwork = value && usesNetwork;
        if (IsPriceBusy == value)
        {
            OnPropertyChanged(nameof(PriceActivityText));
            OnPropertyChanged(nameof(IsPriceTransferActive));
            return;
        }

        IsPriceBusy = value;
    }

    private (DateOnly Start, DateOnly End) ResolveDateRange()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        if (!SelectedDateRange.IsCustom)
        {
            return (SelectedDateRange.Start(today), today);
        }

        if (CustomStartDate is null || CustomEndDate is null)
        {
            throw new ArgumentException("Informe as duas datas do período personalizado.");
        }

        var start = DateOnly.FromDateTime(CustomStartDate.Value.Date);
        var end = DateOnly.FromDateTime(CustomEndDate.Value.Date);
        DataWindow.Validate(start, end, today);
        return (start, end);
    }

    private (decimal? Minimum, decimal? Maximum) ParsePriceRange()
    {
        var minimum = ParseOptionalDecimal(MinimumPriceText, "preço mínimo");
        var maximum = ParseOptionalDecimal(MaximumPriceText, "preço máximo");
        if (minimum < 0 || maximum < 0)
        {
            throw new ArgumentException("A faixa de preço não aceita valores negativos.");
        }

        if (minimum is not null && maximum is not null && minimum > maximum)
        {
            throw new ArgumentException("O preço mínimo deve ser menor ou igual ao preço máximo.");
        }

        return (minimum, maximum);
    }

    private static decimal? ParseOptionalDecimal(string text, string label)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        if (decimal.TryParse(text, NumberStyles.Number | NumberStyles.AllowCurrencySymbol, CultureInfo.CurrentCulture, out var value))
        {
            return value;
        }

        throw new ArgumentException($"O {label} não é válido.");
    }

    private void NotifyCommands()
    {
        if (_calibrationCancellation is not null && !CanEvaluatePc)
            _calibrationCancellation.Cancel();
        foreach (var command in new ICommand[]
                 {
                     SearchCommand, PreviousContractPageCommand, NextContractPageCommand, EvaluatePcCommand,
                     RestartItemSearchCommand,
                     CalculateExactContractCountCommand, CancelExactContractCountCommand,
                     LoadNextItemPageCommand, FireBatchesCommand, ApplyPriceFilterCommand,
                     StopItemSearchCommand, CalculatePreflightCommand, StartSyncCommand,
                     PauseSyncCommand, CancelIndexCommand, HydrateCommand, RetryPendingCommand,
                     OpenPncpCommand, AccessDocumentsCommand, AccessItemDocumentsCommand,
                     ClearDocumentCacheCommand,
                     CancelDocumentOperationCommand,
                     ExportBackupCommand, ImportBackupCommand, ExportPriceDatabaseCommand, ImportPriceDatabaseCommand, ExportUpdatesCommand, ImportUpdatesCommand, CompactDatabaseCommand, CancelFileOperationCommand, GitHubUpdateCommand,
                     ClearBackupRecoveriesCommand, ClearCacheCommand,
                     ToggleDesktopShortcutCommand,
                     ManageSweetCodesCommand, ToggleContractsPanelCommand,
                     CloseContractsPanelCommand, OpenSelectedContractCacheCommand,
                     ToggleMaintenancePanelCommand,
                     UpdateCatalogCommand, PauseCatalogCommand, CancelCatalogCommand,
                     EstimateAndActivatePriceCacheCommand, PausePriceCacheCommand,
                     CancelPriceCacheCommand, DisablePriceCacheCommand,
                     RemovePriceCacheCommand, ToggleAggressivePriceCacheCommand,
                     EstimateAndActivateNationalPriceIndexCommand,
                     PauseNationalPriceIndexCommand, CancelNationalPriceIndexCommand,
                     DisableNationalPriceIndexCommand, RemoveNationalPriceIndexCommand,
                     ToggleAggressiveNationalPriceIndexCommand,
                     UseQuotationSampleCommand, UpdateQuotationSampleCommand,
                     AdjustQuotationWeightsCommand,
                     ConfirmQuotationBasketCommand, ConfirmLatestManualBasketsCommand, ExportQuotationCommand,
                     ExportQuotationWithoutEvidenceCommand, ExportQuotationWordCommand, ExportQuotationPriceWordCommand,
                     ExportQuotationPackageCommand, ImportQuotationPackageCommand,
                     PreviousQuotationBasketPageCommand, NextQuotationBasketPageCommand,
                     NewQuotationCommand, NewQuotationItemCommand,
                     RenameQuotationCommand, DeleteQuotationCommand,
                     ToggleQuotationMedicationCommand, OrganizeQuotationItemsCommand, RemoveDuplicateQuotationPricesCommand, ManageQuotationGroupsCommand,
                     DeleteQuotationLineCommand, ImportQuotationCommand, AiQuotationCommand,
                     RenameQuotationLineCommand,
                     ResumeQuotationAutomationCommand, CancelQuotationAutomationCommand,
                     RefineQuotationPromptsCommand,
                     OpenRestrictiveQuotationSearchCommand,
                     OpenIntermediateQuotationSearchCommand, OpenBroadQuotationSearchCommand,
                     RenameManualBasketCommand, DeleteManualBasketCommand,
                     RemoveManualBasketReferenceCommand, AccessQuotationDocumentsCommand,
                     OpenQuotationItemCommand
                 })
        {
            switch (command)
            {
                case AsyncRelayCommand asyncCommand:
                    asyncCommand.NotifyCanExecuteChanged();
                    break;
                case AsyncRelayCommand<ContractRecord> asyncContractCommand:
                    asyncContractCommand.NotifyCanExecuteChanged();
                    break;
                case AsyncRelayCommand<ItemSearchDisplayRow> asyncItemSearchCommand:
                    asyncItemSearchCommand.NotifyCanExecuteChanged();
                    break;
                case AsyncRelayCommand<QuotationReferenceDisplay> asyncReferenceCommand:
                    asyncReferenceCommand.NotifyCanExecuteChanged();
                    break;
                case RelayCommand relayCommand:
                    relayCommand.NotifyCanExecuteChanged();
                    break;
                case RelayCommand<ContractRecord> contractCommand:
                    contractCommand.NotifyCanExecuteChanged();
                    break;
                case RelayCommand<QuotationReferenceDisplay> referenceCommand:
                    referenceCommand.NotifyCanExecuteChanged();
                    break;
            }
        }
    }

    private static bool HasHttpStatus(Exception exception, HttpStatusCode statusCode) =>
        exception is HttpRequestException requestException && requestException.StatusCode == statusCode ||
        exception.InnerException is not null && HasHttpStatus(exception.InnerException, statusCode);

    private static string GetSynchronizationErrorMessage(Exception exception)
    {
        if (HasHttpStatus(exception, HttpStatusCode.TooManyRequests))
        {
            return "O PNCP interrompeu as consultas por excesso de requisições (erro 429). " +
                   "O progresso foi preservado. Aguarde alguns minutos e use Atualizar para retomar " +
                   "a sequência de contratações, itens e preços.";
        }

        if (!HasHttpStatus(exception, HttpStatusCode.GatewayTimeout))
        {
            return exception.Message;
        }

        return "O servidor do PNCP demorou para responder (erro 504). " +
               "O checkpoint foi preservado. Use Atualizar para tentar novamente " +
               $"em aproximadamente {SyncService.AutomaticRetryDelay.TotalMinutes:N0} minutos.";
    }

    private static IReadOnlyList<SearchGeoFilter> BuildGeoFilters()
    {
        var filters = new List<SearchGeoFilter>
        {
            SearchGeoFilter.All,
            SearchGeoFilter.NearRibeirao,
            SearchGeoFilter.Southeast
        };
        filters.AddRange(new[]
        {
            "AC", "AL", "AP", "AM", "BA", "CE", "DF", "ES", "GO", "MA", "MT", "MS",
            "MG", "PA", "PB", "PR", "PE", "PI", "RJ", "RN", "RS", "RO", "RR", "SC",
            "SP", "SE", "TO"
        }.Select(SearchGeoFilter.State));
        return filters;
    }

    private static string BuildPreflightSummary(PreflightEstimate estimate) =>
        $"{estimate.ExactContractCount:N0} contratações | " +
        $"rede {FormatBytes(estimate.EstimatedTransferBytes)} | " +
        $"banco {FormatBytes(estimate.EstimatedDatabaseMinBytes)}-{FormatBytes(estimate.EstimatedDatabaseMaxBytes)} | " +
        $"cache total potencial {FormatBytes(estimate.EstimatedFullCacheMinBytes)}-{FormatBytes(estimate.EstimatedFullCacheMaxBytes)} | " +
        $"livre {FormatBytes(estimate.AvailableFreeBytes)} | " +
        $"~{estimate.EstimatedRequests:N0} requisições / {FormatDuration(estimate.EstimatedDuration)} | PDFs: 0 bytes";

    private static string FormatBytes(long bytes)
    {
        string[] suffixes = ["B", "KiB", "MiB", "GiB", "TiB"];
        var value = (double)Math.Max(0, bytes);
        var suffix = 0;
        while (value >= 1024 && suffix < suffixes.Length - 1)
        {
            value /= 1024;
            suffix++;
        }

        return $"{value:N1} {suffixes[suffix]}";
    }

    private static string FormatDuration(TimeSpan duration)
    {
        if (duration.TotalDays >= 1)
        {
            return $"{duration.TotalDays:N1} dias";
        }

        if (duration.TotalHours >= 1)
        {
            return $"{duration.TotalHours:N1} horas";
        }

        if (duration.TotalMinutes >= 1)
        {
            return $"{duration.TotalMinutes:N0} minutos";
        }

        return $"{Math.Max(1, duration.TotalSeconds):N0} segundos";
    }

    private static string FormatDurationRange(TimeSpan minimum, TimeSpan maximum) =>
        $"{FormatDuration(minimum)} a {FormatDuration(maximum)}";
}
