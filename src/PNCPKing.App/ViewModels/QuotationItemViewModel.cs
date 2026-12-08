using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows.Media.Imaging;
using PNCPKing.Core.Interfaces;
using PNCPKing.Core.Models;
using PNCPKing.Core.Quotations;
using PNCPKing.Core.Search;
using PNCPKing.Infrastructure.Services;
using SearchParser = PNCPKing.Core.Search.SearchText;

namespace PNCPKing.App.ViewModels;

public sealed class QuotationItemViewModel : ObservableObject, IAsyncDisposable
{
    private readonly MainViewModel _main;
    private readonly QuotationService _quotations;
    private readonly IQuotationItemSearchService _itemSearch;
    private readonly ISweetCodeRepository _sweetCodes;
    private readonly IInternetPriceService _internetPrices;
    private readonly IInternetEvidenceStore _evidenceStore;
    private readonly IContractRelevantPageService _relevantPages;
    private readonly IPdfPageRasterizer _rasterizer;
    private readonly ICatalogRepository _catalogRepository;
    private readonly ICatalogSearchService _catalogSearch;
    private readonly string _dataFolder;
    private readonly Guid _projectId;
    private readonly Guid _lineId;
    private readonly UiBatchBuffer<ItemSearchDisplayRow> _searchResultBuffer;
    private readonly HashSet<string> _searchRowKeys = new(StringComparer.Ordinal);
    private QuotationLineDisplay? _line;
    private QuotationBasketDisplay? _selectedBasket;
    private QuotationPriceDisplayRow? _selectedPrice;
    private QuotationReferenceDisplay? _selectedReference;
    private ItemSearchDisplayRow? _selectedSearchRow;
    private InternetPriceDraft? _selectedDraft;
    private ReferenceViewScope _referenceScope = ReferenceViewScope.InBasket;
    private ItemSearchPromptSlot _selectedPromptSlot = ItemSearchPromptSlot.Restrictive;
    private QuotationItemSearchWorkspace? _workspace;
    private QuotationSearchJournal.SearchGroup? _requestedVisibleReport;
    // Origin of the rows already owned by the open view. Loading a saved slot clears this boundary.
    private (QuotationItemSearchWorkspace Workspace, DateTimeOffset Start, int FirstRow, bool FromStart)? _displayedSearch;
    private string _searchText = string.Empty;
    private SearchGeoFilter _selectedGeoFilter = SearchGeoFilter.All;
    private SearchSortOption _selectedSortOption;
    private DateRangeOption _selectedDateRange;
    private DateTime? _customStartDate;
    private DateTime? _customEndDate;
    private string _minimumPriceText = string.Empty;
    private string _maximumPriceText = string.Empty;
    private int _batchCount = ItemSearchDefaults.InitialBatchCount;
    private bool _sweetCodeEnabled;
    private string? _selectedSweetCode;
    private string _searchSummary = "Selecione um prompt e pesquise.";
    private double _searchProgress;
    private string _progressText = "Carregando progresso…";
    private string _documentSummary = "Selecione uma referência e prepare as páginas relevantes.";
    private string? _relevantPdfPath;
    private bool _isBusy;
    private bool _isSearchBusy;
    private bool _refreshPending;
    private bool _disposed;
    private DateTimeOffset _lastRefresh = DateTimeOffset.MinValue;
    private CancellationTokenSource? _searchCancellation;
    private TaskCompletionSource? _searchCompletion;
    private CancellationTokenSource? _summaryCancellation;
    private int _searchGeneration;
    private int _summaryGeneration;
    private string _catalogQuery = string.Empty;
    private CatalogKindOption _selectedCatalogKind = new("Todos", null);
    private CatalogSearchResultDisplay? _selectedCatalogResult;
    private CatalogHierarchyFilter? _catalogHierarchyFilter;
    private bool _catalogAvailable;
    private bool _catalogHierarchyLoaded;
    private bool _isCatalogSearchBusy;
    private int _catalogPage = 1;
    private int _catalogTotalCandidates;
    private string _catalogStatus = "Verificando o catálogo local…";

    public QuotationItemViewModel(
        MainViewModel main,
        QuotationService quotations,
        IQuotationItemSearchService itemSearch,
        ISweetCodeRepository sweetCodes,
        IInternetPriceService internetPrices,
        IInternetEvidenceStore evidenceStore,
        IContractRelevantPageService relevantPages,
        IPdfPageRasterizer rasterizer,
        string dataFolder,
        Guid projectId,
        Guid lineId)
    {
        _main = main;
        _quotations = quotations;
        _itemSearch = itemSearch;
        _sweetCodes = sweetCodes;
        _internetPrices = internetPrices;
        _evidenceStore = evidenceStore;
        _relevantPages = relevantPages;
        _rasterizer = rasterizer;
        _catalogRepository = main.CatalogRepository;
        _catalogSearch = main.CatalogSearchService;
        _dataFolder = dataFolder;
        _projectId = projectId;
        _lineId = lineId;
        _searchResultBuffer = new UiBatchBuffer<ItemSearchDisplayRow>(rows =>
        {
            foreach (var row in rows)
            {
                SearchRows.Add(row);
            }
        });
        GeoFilters = BuildGeoFilters();
        SortOptions =
        [
            new SearchSortOption("Relevância", SearchSort.Relevance),
            new SearchSortOption("Mais recentes", SearchSort.Newest),
            new SearchSortOption("Mais próximas", SearchSort.Nearest)
        ];
        _selectedSortOption = SortOptions[2];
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
        _customStartDate = DataWindow.Start(DateOnly.FromDateTime(DateTime.Today)).ToDateTime(TimeOnly.MinValue);
        _customEndDate = DateTime.Today;
        _main.TimedQuotationProgressChanged += OnTimedProgress;
        _main.PropertyChanged += OnMainPropertyChanged;
        CatalogKinds =
        [
            _selectedCatalogKind,
            new CatalogKindOption("CATMAT", CatalogKind.Catmat),
            new CatalogKindOption("CATSER", CatalogKind.Catser)
        ];
        UpdateProgress(_main.LatestTimedQuotationProgress);
    }

    public MainViewModel Main => _main;
    public Guid ProjectId => _projectId;
    public Guid LineId => _lineId;
    public IReadOnlyList<SearchGeoFilter> GeoFilters { get; }
    public IReadOnlyList<SearchSortOption> SortOptions { get; }
    public IReadOnlyList<DateRangeOption> DateRanges { get; }
    public ObservableCollection<QuotationBasketDisplay> Baskets { get; } = [];
    public ObservableCollection<QuotationReferenceDisplay> References { get; } = [];
    public ObservableCollection<QuotationPriceDisplayRow> VisibleReferences { get; } = [];
    public ObservableCollection<ItemSearchDisplayRow> SearchRows { get; } = [];
    public ObservableCollection<InternetPriceDraft> Drafts { get; } = [];
    public ObservableCollection<DocumentThumbnailDisplay> DocumentThumbnails { get; } = [];
    public ObservableCollection<string> SweetCodeExpressions { get; } = [];
    public ObservableCollection<CatalogSearchResultDisplay> CatalogResults { get; } = [];
    public ObservableCollection<CatalogHierarchyNode> CatalogHierarchy { get; } = [];
    public IReadOnlyList<CatalogKindOption> CatalogKinds { get; }

    public QuotationLineDisplay? Line
    {
        get => _line;
        private set
        {
            if (SetProperty(ref _line, value))
            {
                OnPropertyChanged(nameof(Header));
                OnPropertyChanged(nameof(ItemSummary));
                OnPropertyChanged(nameof(CatalogSelectionSummary));
                OnPropertyChanged(nameof(CanEditRequestedDetails));
            }
        }
    }

    public string Header => Line?.Description ?? "Item da cotação";

    public string ItemSummary
    {
        get
        {
            if (Line is null)
            {
                return string.Empty;
            }

            var quantity = Line.Line.RequestedQuantity > 0
                ? $"Quantidade {Line.Line.RequestedQuantity:0.####}"
                : "Quantidade não informada";
            var unit = string.IsNullOrWhiteSpace(Line.Line.RequestedUnit)
                ? "unidade não informada"
                : $"unidade {Line.Line.RequestedUnit}";
            return $"{quantity} · {unit} · alvo {Line.RequestedBasketSize:N0} preços · " +
                   $"coletados {Line.CollectedCount:N0} · elegíveis {Line.EligibleCount:N0} · " +
                   $"nível {Line.ActivePromptLevel} · situação {Line.Status}";
        }
    }

    public bool CanEditRequestedDetails =>
        Line is not null && !_disposed && !IsBusy && !IsSearchBusy &&
        !_main.IsPriceBusy && !_main.IsQuotationAutomationRunning;

    public bool CanConfirmBasket => SelectedBasket is not null && !IsBusy && !IsInteracting && !_main.IsFileBusy;

    private void OnMainPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(MainViewModel.IsFileBusy)) OnPropertyChanged(nameof(CanConfirmBasket));
        if (args.PropertyName is nameof(MainViewModel.IsQuotationAutomationRunning) or nameof(MainViewModel.IsPriceBusy))
            OnPropertyChanged(nameof(CanEditRequestedDetails));
    }

    public string CatalogQuery
    {
        get => _catalogQuery;
        set => SetProperty(ref _catalogQuery, value);
    }

    public CatalogKindOption SelectedCatalogKind
    {
        get => _selectedCatalogKind;
        set
        {
            if (SetProperty(ref _selectedCatalogKind, value))
            {
                _catalogHierarchyFilter = null;
                OnPropertyChanged(nameof(CatalogHierarchyLabel));
            }
        }
    }

    public CatalogSearchResultDisplay? SelectedCatalogResult
    {
        get => _selectedCatalogResult;
        set => SetProperty(ref _selectedCatalogResult, value);
    }

    public bool IsCatalogAvailable
    {
        get => _catalogAvailable;
        private set => SetProperty(ref _catalogAvailable, value);
    }

    public bool IsCatalogSearchBusy
    {
        get => _isCatalogSearchBusy;
        private set => SetProperty(ref _isCatalogSearchBusy, value);
    }

    public int CatalogPage
    {
        get => _catalogPage;
        private set
        {
            if (SetProperty(ref _catalogPage, Math.Max(1, value)))
            {
                OnPropertyChanged(nameof(CatalogPageSummary));
            }
        }
    }

    public int CatalogTotalCandidates
    {
        get => _catalogTotalCandidates;
        private set
        {
            if (SetProperty(ref _catalogTotalCandidates, value))
            {
                OnPropertyChanged(nameof(CatalogPageSummary));
            }
        }
    }

    public string CatalogPageSummary => CatalogTotalCandidates == 0
        ? "Nenhum candidato"
        : $"Página {CatalogPage:N0} · {CatalogTotalCandidates:N0} candidato(s) ordenado(s)";

    public string CatalogStatus
    {
        get => _catalogStatus;
        private set => SetProperty(ref _catalogStatus, value);
    }

    public string CatalogHierarchyLabel => _catalogHierarchyFilter is null
        ? "Toda a hierarquia"
        : "Filtro da árvore aplicado";

    public string CatalogSelectionSummary => Line?.Line.CatalogSelection switch
    {
        null => "Código principal: nenhum",
        { IsActive: false } selection =>
            $"Código principal: {selection.Label} — INATIVO; escolha um substituto.",
        { } selection => $"Código principal: {selection.Label} — {selection.Description}"
    };

    public QuotationBasketDisplay? SelectedBasket
    {
        get => _selectedBasket;
        set
        {
            if (SetProperty(ref _selectedBasket, value))
            {
                SelectedPrice = null;
                RebuildVisibleReferences();
                OnPropertyChanged(nameof(BasketCalculation));
                OnPropertyChanged(nameof(CanConfirmBasket));
            }
        }
    }

    public QuotationPriceDisplayRow? SelectedPrice
    {
        get => _selectedPrice;
        set
        {
            if (SetProperty(ref _selectedPrice, value))
            {
                SelectedReference = value is null
                    ? null
                    : new QuotationReferenceDisplay(value.Source);
            }
        }
    }

    public QuotationReferenceDisplay? SelectedReference
    {
        get => _selectedReference;
        set => SetProperty(ref _selectedReference, value);
    }

    public ItemSearchDisplayRow? SelectedSearchRow
    {
        get => _selectedSearchRow;
        set => SetProperty(ref _selectedSearchRow, value);
    }

    public InternetPriceDraft? SelectedDraft
    {
        get => _selectedDraft;
        set => SetProperty(ref _selectedDraft, value);
    }

    public ReferenceViewScope ReferenceScope
    {
        get => _referenceScope;
        set
        {
            if (SetProperty(ref _referenceScope, value))
            {
                RebuildVisibleReferences();
                OnPropertyChanged(nameof(ReferenceScopeSummary));
            }
        }
    }

    public string ReferenceScopeSummary => ReferenceScope switch
    {
        ReferenceViewScope.InBasket => "Preços da cesta selecionada",
        ReferenceViewScope.EligibleOutsideBasket => "Elegíveis fora da cesta",
        ReferenceViewScope.RejectedOrDuplicate => "Descartados ou duplicados",
        _ => "Todos os preços encontrados"
    };

    public ItemSearchPromptSlot SelectedPromptSlot
    {
        get => _selectedPromptSlot;
        private set
        {
            if (SetProperty(ref _selectedPromptSlot, value))
            {
                OnPropertyChanged(nameof(PromptSlotLabel));
            }
        }
    }

    public string PromptSlotLabel => SelectedPromptSlot switch
    {
        ItemSearchPromptSlot.Restrictive => "Restritivo",
        ItemSearchPromptSlot.Intermediate => "Intermediário",
        ItemSearchPromptSlot.Broad => "Amplo",
        _ => "Personalizado"
    };

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                RefreshSweetCodeSuggestions();
            }
        }
    }

    public SearchGeoFilter SelectedGeoFilter
    {
        get => _selectedGeoFilter;
        set => SetProperty(ref _selectedGeoFilter, value);
    }

    public SearchSortOption SelectedSortOption
    {
        get => _selectedSortOption;
        set => SetProperty(ref _selectedSortOption, value);
    }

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

    public bool IsCustomDateRange => SelectedDateRange.IsCustom;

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
        set => SetProperty(ref _batchCount, Math.Clamp(value, 1, 100));
    }

    public bool SweetCodeEnabled
    {
        get => _sweetCodeEnabled;
        set
        {
            if (SetProperty(ref _sweetCodeEnabled, value))
            {
                _ = _sweetCodes.SetEnabledAsync(value);
                RefreshSweetCodeSuggestions();
            }
        }
    }

    public string? SelectedSweetCode
    {
        get => _selectedSweetCode;
        set => SetProperty(ref _selectedSweetCode, value);
    }

    public string SearchSummary
    {
        get => _searchSummary;
        private set => SetProperty(ref _searchSummary, value);
    }

    public double SearchProgress
    {
        get => _searchProgress;
        private set => SetProperty(ref _searchProgress, value);
    }

    public string ProgressText
    {
        get => _progressText;
        private set => SetProperty(ref _progressText, value);
    }

    public string DocumentSummary
    {
        get => _documentSummary;
        private set => SetProperty(ref _documentSummary, value);
    }

    public string? RelevantPdfPath
    {
        get => _relevantPdfPath;
        private set
        {
            if (SetProperty(ref _relevantPdfPath, value))
            {
                OnPropertyChanged(nameof(CanOpenRelevantPdf));
            }
        }
    }

    public bool CanOpenRelevantPdf =>
        !string.IsNullOrWhiteSpace(RelevantPdfPath) && File.Exists(RelevantPdfPath);

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(CanEditRequestedDetails));
                OnPropertyChanged(nameof(CanConfirmBasket));
            }
        }
    }

    private bool _isInteracting;
    public bool IsInteracting
    {
        get => _isInteracting;
        internal set
        {
            if (SetProperty(ref _isInteracting, value)) OnPropertyChanged(nameof(CanConfirmBasket));
        }
    }

    internal void InvalidateWordReport() => _main.InvalidateQuotationWordReport();

    public bool IsSearchBusy
    {
        get => _isSearchBusy;
        private set
        {
            if (SetProperty(ref _isSearchBusy, value)) OnPropertyChanged(nameof(CanEditRequestedDetails));
        }
    }

    public string BasketCalculation => SelectedBasket is null
        ? "Nenhuma cesta selecionada."
        : $"{SelectedBasket.AggregationMethod} {SelectedBasket.AdoptedPriceText} · " +
          $"menor {SelectedBasket.MinimumPriceText} · maior {SelectedBasket.MaximumPriceText} · " +
          $"desvio máximo em relação aos demais preços {SelectedBasket.MaximumDeviationPercent:N2}% · " +
          $"{SelectedBasket.Status}";

    public bool SearchDefinitionChanged =>
        _workspace is not null && !HasSameDefinition(_workspace, BuildWorkspace());

    public async Task LoadAsync(string? preferredBasketKey = null, QuotationLineAnalysis? savedAnalysis = null)
    {
        if (IsBusy)
        {
            _refreshPending = true;
            return;
        }

        IsBusy = true;
        try
        {
            var previousBasketKey = preferredBasketKey ?? SelectedBasket?.Key;
            var analysis = savedAnalysis ?? await _quotations.GetAnalysisAsync(_projectId, _lineId).ConfigureAwait(true)
                           ?? throw new InvalidOperationException("O item da cotação não existe mais.");
            Line = new QuotationLineDisplay(analysis);
            _main.RefreshQuotationWordItem(analysis);
            if (string.IsNullOrWhiteSpace(CatalogQuery))
            {
                CatalogQuery = analysis.Line.EffectiveDisplayName;
            }
            UpdateProgress(_main.LatestTimedQuotationProgress);
            Baskets.Clear();
            foreach (var basket in analysis.Baskets)
            {
                Baskets.Add(new QuotationBasketDisplay(
                    basket,
                    basket.Key == analysis.Line.SelectedBasketKey,
                    analysis.PriceDecimalPlaces));
            }

            References.Clear();
            foreach (var reference in analysis.References
                         .OrderBy(reference => reference.Source)
                         .ThenByDescending(reference => reference.Adequacy.Total)
                         .ThenBy(reference => reference.UnitPrice))
            {
                References.Add(new QuotationReferenceDisplay(reference));
            }

            Drafts.Clear();
            foreach (var draft in await _internetPrices.GetDraftsAsync(_lineId).ConfigureAwait(true))
            {
                Drafts.Add(draft);
            }

            SelectedBasket = Baskets.FirstOrDefault(item => item.Key == previousBasketKey) ??
                             Baskets.FirstOrDefault(item => item.Key == analysis.Line.SelectedBasketKey) ??
                             Baskets.FirstOrDefault();
            if (_workspace is null)
            {
                var library = await _sweetCodes.LoadAsync().ConfigureAwait(true);
                _sweetCodeEnabled = library.Enabled;
                SweetCodeExpressions.Clear();
                foreach (var expression in library.Expressions)
                {
                    SweetCodeExpressions.Add(expression);
                }

                OnPropertyChanged(nameof(SweetCodeEnabled));
                await LoadPromptSlotAsync(ItemSearchPromptSlot.Restrictive).ConfigureAwait(true);
            }
        }
        finally
        {
            IsBusy = false;
            _lastRefresh = DateTimeOffset.UtcNow;
            if (_refreshPending)
            {
                _refreshPending = false;
                _ = LoadAsync();
            }
        }
    }

    internal void ShowBasketSelection(QuotationLineAnalysis analysis, string? preferredKey)
    {
        if (_disposed || Line is null || (ReferenceEquals(Line.Analysis, analysis) && SelectedBasket?.Key == preferredKey)) return;
        if (!ReferenceEquals(Line.Analysis.Baskets, analysis.Baskets))
        {
            ShowCleanedBasket(analysis, preferredKey);
            return;
        }
        Line.UpdateConfirmation(analysis);
        OnPropertyChanged(nameof(ItemSummary));
        foreach (var basket in Baskets) basket.WasPreviouslySelected = basket.Key == analysis.Line.SelectedBasketKey;
        if (preferredKey is not null && SelectedBasket?.Key != preferredKey)
            SelectedBasket = Baskets.FirstOrDefault(basket => basket.Key == preferredKey) ?? SelectedBasket;
    }

    internal void ShowCleanedBasket(QuotationLineAnalysis analysis, string? preferredKey = null)
    {
        var key = preferredKey ?? (analysis.Line.SelectionConfirmed ? analysis.Line.SelectedBasketKey : SelectedBasket?.Key);
        Line = new QuotationLineDisplay(analysis);
        Baskets.Clear();
        foreach (var basket in analysis.Baskets)
            Baskets.Add(new QuotationBasketDisplay(basket, basket.Key == analysis.Line.SelectedBasketKey, analysis.PriceDecimalPlaces));

        References.Clear();
        foreach (var reference in analysis.References.OrderBy(reference => reference.Source)
                     .ThenByDescending(reference => reference.Adequacy.Total).ThenBy(reference => reference.UnitPrice))
            References.Add(new QuotationReferenceDisplay(reference));

        SelectedBasket = Baskets.FirstOrDefault(basket => basket.Key == key) ??
                         Baskets.FirstOrDefault(basket => basket.WasPreviouslySelected) ?? Baskets.FirstOrDefault();
    }

    public async Task RenameItemAsync(string displayName)
    {
        var previous = Line?.Line.EffectiveDisplayName ?? string.Empty;
        await _quotations.RenameLineDisplayNameAsync(_lineId, displayName).ConfigureAwait(true);
        if (string.IsNullOrWhiteSpace(CatalogQuery) ||
            string.Equals(CatalogQuery.Trim(), previous, StringComparison.Ordinal))
        {
            CatalogQuery = displayName;
        }

        await LoadAsync(SelectedBasket?.Key).ConfigureAwait(true);
        await _main.RefreshQuotationItemAsync(_projectId, _lineId).ConfigureAwait(true);
    }

    public async Task UpdateRequestedDetailsAsync(decimal quantity, string unit)
    {
        if (!CanEditRequestedDetails)
        {
            throw new InvalidOperationException("Aguarde o carregamento e pause a pesquisa ou a automação antes de editar o item.");
        }

        await _quotations.UpdateLineRequestedDetailsAsync(_lineId, quantity, unit)
            .ConfigureAwait(true);
        await LoadAsync(SelectedBasket?.Key).ConfigureAwait(true);
        await _main.RefreshQuotationItemAsync(_projectId, _lineId).ConfigureAwait(true);
    }

    public async Task UpdateDocumentDetailsAsync(string catmatCodeOverride, decimal? minimumOrderQuantity)
    {
        var current = Line?.Analysis ?? throw new InvalidOperationException("Aguarde o carregamento do item.");
        IsBusy = true;
        try
        {
            await _quotations.UpdateLineDocumentDetailsAsync(_lineId, catmatCodeOverride, minimumOrderQuantity)
                .ConfigureAwait(true);
            var updated = current with
            {
                Line = current.Line with
                {
                    CatmatCodeOverride = catmatCodeOverride.Trim(),
                    MinimumOrderQuantity = minimumOrderQuantity
                }
            };
            Line = new QuotationLineDisplay(updated);
            _main.RefreshQuotationWordItem(updated);
        }
        finally { IsBusy = false; }
    }

    public async Task SearchCatalogAsync(int page = 1)
    {
        if (!IsCatalogAvailable)
        {
            throw new InvalidOperationException(
                "A pesquisa será liberada depois que o primeiro snapshot completo de CATMAT e CATSER for publicado.");
        }

        if (string.IsNullOrWhiteSpace(CatalogQuery))
        {
            throw new ArgumentException("Digite um nome, característica ou código para pesquisar.");
        }

        IsCatalogSearchBusy = true;
        try
        {
            var result = await _catalogSearch.SearchAsync(new CatalogSearchQuery(
                    CatalogQuery,
                    SelectedCatalogKind.Kind,
                    _catalogHierarchyFilter,
                    Math.Max(1, page),
                    50))
                .ConfigureAwait(true);
            CatalogResults.Clear();
            foreach (var item in result.Results)
            {
                CatalogResults.Add(new CatalogSearchResultDisplay(item));
            }

            CatalogPage = result.Page;
            CatalogTotalCandidates = result.TotalCandidates;
            SelectedCatalogResult = CatalogResults.FirstOrDefault();
            CatalogStatus = CatalogResults.Count == 0
                ? "Nenhum código ativo corresponde aos termos e ao filtro escolhidos."
                : "Candidatos ativos ordenados por correspondência; verde é igual/equivalente, vermelho é conflito e cinza é ausência.";
        }
        finally
        {
            IsCatalogSearchBusy = false;
        }
    }

    public Task PreviousCatalogPageAsync() => SearchCatalogAsync(Math.Max(1, CatalogPage - 1));
    public Task NextCatalogPageAsync() => SearchCatalogAsync(CatalogPage + 1);

    public void ApplyCatalogHierarchy(CatalogHierarchyNode? node)
    {
        _catalogHierarchyFilter = node?.Filter;
        if (node is not null)
        {
            SelectedCatalogKind = CatalogKinds.First(option => option.Kind == node.Kind);
            _catalogHierarchyFilter = node.Filter;
        }

        OnPropertyChanged(nameof(CatalogHierarchyLabel));
    }

    public async Task AssignSelectedCatalogAsync()
    {
        var entry = SelectedCatalogResult?.Source.Entry
                    ?? throw new InvalidOperationException("Selecione um código ativo para atribuir.");
        await _quotations.SetLineCatalogSelectionAsync(_lineId, new QuotationCatalogSelection
        {
            Kind = entry.Kind,
            Code = entry.Code,
            Description = entry.Description,
            SelectedAt = DateTimeOffset.UtcNow,
            IsActive = true
        }).ConfigureAwait(true);
        await LoadAsync(SelectedBasket?.Key).ConfigureAwait(true);
        await _main.RefreshQuotationItemAsync(_projectId, _lineId).ConfigureAwait(true);
    }

    public async Task RemoveCatalogSelectionAsync()
    {
        await _quotations.SetLineCatalogSelectionAsync(_lineId, null).ConfigureAwait(true);
        await LoadAsync(SelectedBasket?.Key).ConfigureAwait(true);
        await _main.RefreshQuotationItemAsync(_projectId, _lineId).ConfigureAwait(true);
    }

    private async Task RefreshCatalogAvailabilityAsync()
    {
        var states = await _catalogRepository.GetSyncStatesAsync().ConfigureAwait(true);
        IsCatalogAvailable = states.Count == 2 && states.All(state =>
            state.ActiveRecords > 0);
        if (!IsCatalogAvailable)
        {
            CatalogStatus =
                "A pesquisa será liberada depois que o primeiro CATMAT e CATSER completos forem publicados.";
            return;
        }

        CatalogStatus = states.Any(state => state.Status != CatalogSyncStatus.Complete)
            ? "Atualização em andamento; o catálogo publicado anteriormente continua disponível para pesquisa."
            : "Catálogo local completo. Pesquise por descrição oficial, atributo, medida ou código.";
    }

    public async Task EnsureCatalogAreaLoadedAsync()
    {
        await RefreshCatalogAvailabilityAsync().ConfigureAwait(true);
        if (_catalogHierarchyLoaded || !IsCatalogAvailable)
        {
            return;
        }

        CatalogHierarchy.Clear();
        foreach (var kind in new[] { CatalogKind.Catmat, CatalogKind.Catser })
        {
            var root = new CatalogHierarchyNode
            {
                Label = kind == CatalogKind.Catmat ? "CATMAT — materiais" : "CATSER — serviços",
                Kind = kind,
                Level = 0
            };
            root.PrepareLazyChildren();
            CatalogHierarchy.Add(root);
        }

        _catalogHierarchyLoaded = true;
    }

    public async Task LoadCatalogHierarchyChildrenAsync(CatalogHierarchyNode node)
    {
        if (node.IsPlaceholder || node.ChildrenLoaded)
        {
            return;
        }

        var children = await _catalogRepository
            .GetHierarchyChildrenAsync(node.Kind, node.Filter)
            .ConfigureAwait(true);
        node.Children.Clear();
        foreach (var child in children)
        {
            var childNode = new CatalogHierarchyNode
            {
                Label = string.IsNullOrWhiteSpace(child.Code) ? child.Name : $"{child.Code} — {child.Name}",
                Kind = child.Kind,
                Level = child.Level,
                Filter = child.Filter
            };
            if (child.HasChildren)
            {
                childNode.PrepareLazyChildren();
            }

            node.Children.Add(childNode);
        }

        node.ChildrenLoaded = true;
    }

    public async Task LoadPromptSlotAsync(ItemSearchPromptSlot slot)
    {
        if (Line is null)
        {
            return;
        }

        if (_workspace is not null &&
            !string.IsNullOrWhiteSpace(SearchText) &&
            !SearchDefinitionChanged)
        {
            await _itemSearch.SavePreferencesAsync(BuildWorkspace()).ConfigureAwait(true);
        }

        SelectedPromptSlot = slot;
        var seed = CreateSeedWorkspace(slot);
        var state = await _itemSearch.LoadAsync(seed).ConfigureAwait(true);
        ApplyWorkspace(state);
    }

    public void InsertSelectedSweetCode()
    {
        if (string.IsNullOrWhiteSpace(SelectedSweetCode))
        {
            return;
        }

        SearchText = string.IsNullOrWhiteSpace(SearchText)
            ? SelectedSweetCode
            : $"{SearchText.Trim()} {SelectedSweetCode.Trim()}";
    }

    public async Task RunSearchAsync(bool restart)
    {
        if (IsSearchBusy)
        {
            return;
        }

        var workspace = BuildWorkspace();
        _ = SearchParser.Parse(workspace.SearchText);
        IsSearchBusy = true;
        _searchCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        SearchProgress = 0;
        _summaryCancellation?.Cancel();
        _summaryCancellation?.Dispose();
        _summaryCancellation = null;
        Interlocked.Increment(ref _summaryGeneration);
        _searchCancellation?.Cancel();
        _searchCancellation?.Dispose();
        _searchCancellation = new CancellationTokenSource();
        var searchGeneration = Interlocked.Increment(ref _searchGeneration);
        var firstRow = restart ? 0 : SearchRows.Count;
        var priorDisplay = _displayedSearch;
        _displayedSearch = null;
        if (restart)
        {
            _searchResultBuffer.Clear();
            SearchRows.Clear();
            _searchRowKeys.Clear();
        }

        QuotationItemObservation? observation = null;
        if (_main.IsTrackingQuotation && Line is { } item && _main.SelectedQuotationProject is { } project && project.Id == _projectId)
        {
            try
            {
                var journal = _main.SearchJournal;
                if (!restart && QuotationItemObservation.PrepareResume(journal, _projectId, workspace) is { } restore)
                    await restore.ConfigureAwait(true);
                if (_main.SelectedQuotationProject?.Id == _projectId && searchGeneration == Volatile.Read(ref _searchGeneration))
                    observation = QuotationItemObservation.Begin(journal, _projectId, project.Name, item.Description, workspace, restart,
                        item.Line.PromptSet, item.Line.SearchText);
            }
            catch (Exception) { /* The search still uses its own workspace if the report archive is unavailable. */ }
        }
        try
        {
            SearchSummary =
                "Pesquisa no banco local em andamento; a contagem será refinada depois dos resultados visíveis.";
            var progress = new Progress<QuotationItemSearchProgress>(value =>
            {
                SearchProgress = value.Percentage;
                SearchSummary =
                    $"{value.Message} Nesta ação: {value.ProcessedContracts:N0}/{value.RequestedContracts:N0}; " +
                    $"total: {value.ContractsExamined:N0} contratos, {value.MatchedItems:N0} itens, " +
                    $"{value.RevealedPrices:N0} preços do banco local; " +
                    $"restantes ainda não estimadas.";
            });
            var rowProgress = new Progress<IReadOnlyList<ItemSearchRow>>(rows =>
            {
                if (searchGeneration == Volatile.Read(ref _searchGeneration))
                {
                    QueueSearchRows(rows);
                }
            });
            var state = await _itemSearch.RunAsync(
                    workspace,
                    restart,
                    progress,
                    rowProgress,
                    _searchCancellation.Token, observation)
                .ConfigureAwait(true);
            if (searchGeneration != Volatile.Read(ref _searchGeneration))
            {
                return;
            }

            QueueSearchRows(state.Rows);
            await _searchResultBuffer.FlushAsync().ConfigureAwait(true);
            ApplyWorkspace(state, replaceRows: false);
            if (!_searchCancellation.IsCancellationRequested)
            {
                if (observation != null) observation.Finish(state.Workspace);
                else if (!restart && priorDisplay is { } previous && SameVisibleCriteria(previous.Workspace, workspace))
                    _displayedSearch = (state.Workspace, previous.Start, previous.FirstRow, previous.FromStart);
                else
                    _displayedSearch = (state.Workspace, workspace.UpdatedAt, firstRow, restart);
            }
            SearchProgress = 100;
            StartDeferredSummary(workspace);
        }
        catch (OperationCanceledException)
        {
            observation?.Fail();
            SearchSummary = "Pesquisa interrompida; o checkpoint do último contrato concluído foi preservado.";
            var state = await _itemSearch.LoadAsync(workspace, CancellationToken.None).ConfigureAwait(true);
            QueueSearchRows(state.Rows);
            await _searchResultBuffer.FlushAsync().ConfigureAwait(true);
            ApplyWorkspace(state, replaceRows: false);
        }
        catch
        {
            observation?.Fail();
            throw;
        }
        finally
        {
            IsSearchBusy = false;
            _searchCompletion?.TrySetResult();
            _searchCompletion = null;
        }
    }

    public async Task ApplyPriceFilterAsync()
    {
        var workspace = BuildWorkspace();
        if (SearchDefinitionChanged && workspace.Checkpoint.ContractsExamined > 0)
        {
            throw new InvalidOperationException(
                "Os critérios principais foram alterados. Use Pesquisar para confirmar o reinício deste prompt.");
        }

        await _itemSearch.SavePreferencesAsync(workspace).ConfigureAwait(true);
        ApplyWorkspace(await _itemSearch.LoadAsync(workspace).ConfigureAwait(true));
        SearchSummary = $"Faixa aplicada: {SearchRows.Count:N0} linha(s) visível(is).";
    }

    private static bool SameVisibleCriteria(QuotationItemSearchWorkspace a, QuotationItemSearchWorkspace b) =>
        a.LineId == b.LineId && a.Slot == b.Slot && a.SearchText == b.SearchText &&
        a.GeoFilter == b.GeoFilter && a.StartDate == b.StartDate && a.EndDate == b.EndDate && a.Sort == b.Sort &&
        a.MinimumUnitPrice == b.MinimumUnitPrice && a.MaximumUnitPrice == b.MaximumUnitPrice && a.BatchCount == b.BatchCount;

    internal async Task<QuotationSearchJournal.SearchGroup?> ReportVisibleSearchAsync()
    {
        if (_displayedSearch is not { } view || IsSearchBusy || !ReferenceEquals(_workspace, view.Workspace) ||
            Line is not { } item || _main.SelectedQuotationProject is not { } project || project.Id != _projectId) return null;
        if (_requestedVisibleReport != null) return _requestedVisibleReport;
        var journal = _main.SearchJournal;
        var group = journal.CreateStandalone(_projectId, project.Name, _lineId, item.Description, view.Start);
        var entry = group.Add(QuotationItemObservation.Definition(view.Workspace))!;
        entry.Start(view.Start);
        entry.Partial(view.FromStart
            ? "Acompanhamento desligado. Linhas visíveis da busca deste item. A cobertura do cache e a paginação não foram observadas."
            : "Acompanhamento desligado. Apenas linhas acrescentadas à tela desde Continuar. O histórico anterior e a cobertura do cache não foram observados.");
        var count = SearchRows.Count;
        var generation = _searchGeneration;
        for (var i = view.FirstRow; i < count;)
        {
            if (!Current()) throw new InvalidOperationException("A pesquisa do item mudou durante a emissão.");
            var rows = new ItemSearchRow[Math.Min(64, count - i)];
            for (var j = 0; j < rows.Length; j++) rows[j] = SearchRows[i++].Source;
            entry.Rows(rows);
            if (entry.PendingArchive is { } pending) await pending.ConfigureAwait(true);
            if (i < count) await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
        }
        if (!Current()) throw new InvalidOperationException("A pesquisa do item mudou durante a emissão.");
        entry.End(view.Workspace.Checkpoint.CandidateSetExhausted, endedAt: view.Workspace.UpdatedAt);
        journal.KeepStandalone(group);
        _requestedVisibleReport = group;
        return group;

        bool Current() => !_disposed && !IsSearchBusy && generation == _searchGeneration && ReferenceEquals(_workspace, view.Workspace) &&
            SearchRows.Count == count && _main.SelectedQuotationProject?.Id == _projectId;
    }

    public void StopSearch() => _searchCancellation?.Cancel();

    public async Task PrepareForRetentionAsync()
    {
        StopSearch();
        _summaryCancellation?.Cancel();
        if (_searchCompletion is { } completion)
            await completion.Task.ConfigureAwait(true);
        while (IsBusy)
            await Task.Delay(50).ConfigureAwait(true);
        Interlocked.Increment(ref _searchGeneration);
        Interlocked.Increment(ref _summaryGeneration);
        _workspace = null;
        _searchResultBuffer.Clear();
        SearchRows.Clear();
        _searchRowKeys.Clear();
        Baskets.Clear();
        References.Clear();
        VisibleReferences.Clear();
    }

    private async Task ReloadSavedManualBasketAsync(string basketKey, QuotationLineAnalysis? savedAnalysis = null)
    {
        var analysis = await _main.ConfirmManualBasketAfterSaveAsync(
            _projectId, _lineId, basketKey, savedAnalysis).ConfigureAwait(true);
        await LoadAsync(basketKey, analysis).ConfigureAwait(true);
    }

    private async Task ShowAddedPncpPriceAsync(string basketKey, string priceId, QuotationLineAnalysis? savedAnalysis = null)
    {
        var analysis = await _main.ConfirmManualBasketAfterSaveAsync(_projectId, _lineId, basketKey, savedAnalysis);
        if (analysis is null) return;
        ShowBasketSelection(analysis, basketKey);
        _main.ShowSavedQuotationItem(analysis, basketKey, priceId);
        if (ReferenceScope is ReferenceViewScope.EligibleOutsideBasket or ReferenceViewScope.RejectedOrDuplicate)
            ReferenceScope = ReferenceViewScope.InBasket;
        SelectedPrice = VisibleReferences.FirstOrDefault(row => row.Id == priceId);
        ProgressText = analysis.Line.SelectionConfirmed ? "Preço do PNCP incluído. Cesta confirmada." :
            "Preço do PNCP incluído. A cesta aguarda confirmação da ressalva.";
    }

    public async Task AddSearchRowsAsync(IReadOnlyList<ItemSearchDisplayRow> rows)
    {
        if (Line is null || rows.Count == 0)
        {
            return;
        }

        var valid = rows
            .Where(row =>
                row.Source.PriceState == ItemSearchPriceState.Homologated &&
                row.Source.Result is { IsActive: true, HomologatedUnitValue: > 0 })
            .Select(row => row.Source)
            .ToArray();
        if (valid.Length == 0)
        {
            throw new InvalidOperationException("Selecione preços homologados ativos e positivos.");
        }

        var basket = await EnsureManualBasketAsync(copyAutomatic: true).ConfigureAwait(true);
        var line = Line.Line;
        var saved = await _quotations.SaveManualBasketAsync(
            _projectId,
            line.Id,
            new QuotationLineInput(
                line.Description,
                line.RequestedQuantity,
                line.RequestedUnit,
                line.MinimumUnitPrice,
                line.MaximumUnitPrice)
            {
                Weights = line.Weights,
                RequestedBasketSize = line.RequestedBasketSize
            },
            basket?.Id,
            basket?.Name ?? NextManualName(),
            valid).ConfigureAwait(true);
        var first = valid[0];
        await ShowAddedPncpPriceAsync(saved.Basket.Key,
            $"{first.Contract.PncpId}|{first.Item.ItemNumber}|{first.Result!.ResultSequence}", saved.Analysis);
    }

    public async Task SetReferenceMembershipAsync(
        QuotationPriceDisplayRow row,
        bool include)
    {
        if (Line is null)
        {
            return;
        }

        if (!include)
        {
            SelectedPrice = row;
            await RemoveSelectedReferenceAsync().ConfigureAwait(true);
            return;
        }

        QuotationManualBasket basket;
        if (SelectedBasket?.Source is { IsManual: true, ManualBasketId: not null } manual)
        {
            basket = await _quotations.AddManualBasketReferenceAsync(
                    _lineId,
                    manual.ManualBasketId.Value,
                    row.Id)
                .ConfigureAwait(true);
        }
        else if (SelectedBasket is not null)
        {
            basket = await _quotations.CreateManualCopyAsync(
                    Line.Analysis,
                    SelectedBasket.Source)
                .ConfigureAwait(true);
            basket = await _quotations.AddManualBasketReferenceAsync(
                    _lineId,
                    basket.Id,
                    row.Id)
                .ConfigureAwait(true);
        }
        else
        {
            basket = await _quotations.CreateManualBasketAsync(
                    _lineId,
                    NextManualName(),
                    [row.Id])
                .ConfigureAwait(true);
        }

        if (row.Source.Source == QuotationReferenceSource.PncpIncisoII)
            await ShowAddedPncpPriceAsync(basket.Key, row.Id).ConfigureAwait(true);
        else
            await ReloadSavedManualBasketAsync(basket.Key).ConfigureAwait(true);
    }

    public async Task RemoveSelectedReferenceAsync()
    {
        if (Line is null || SelectedBasket is null || SelectedPrice is null)
        {
            return;
        }

        if (SelectedBasket.Source.IsManual &&
            SelectedBasket.Source.ManualBasketId is { } basketId)
        {
            await _quotations.RemoveManualBasketReferenceAsync(
                basketId,
                SelectedPrice.Id).ConfigureAwait(true);
            await ReloadSavedManualBasketAsync(SelectedBasket.Key).ConfigureAwait(true);
            return;
        }

        var copied = await _quotations.CreateManualCopyAsync(
            Line.Analysis,
            SelectedBasket.Source,
            excludedReferenceId: SelectedPrice.Id).ConfigureAwait(true);
        await ReloadSavedManualBasketAsync(copied.Key).ConfigureAwait(true);
    }

    public async Task TransferPricesAsync(
        string sourceBasketKey,
        string destinationBasketKey,
        IReadOnlyList<string> referenceIds)
    {
        if (!CanEditRequestedDetails)
            throw new InvalidOperationException("Aguarde o carregamento e pause a pesquisa ou a automação antes de transferir preços.");
        var destinationId = await _quotations.TransferBasketReferencesAsync(
            _projectId, _lineId, sourceBasketKey, destinationBasketKey, referenceIds).ConfigureAwait(true);
        InvalidateWordReport();
        await LoadAsync($"manual:{destinationId:N}").ConfigureAwait(true);
        await _main.RefreshQuotationItemAsync(_projectId, _lineId).ConfigureAwait(true);
        ProgressText = $"{referenceIds.Count:N0} preço(s) transferido(s). Revise os valores e confirme a cesta desejada.";
    }

    public async Task ConfirmSelectedBasketAsync()
    {
        if (Line is null || SelectedBasket is null || _main.IsFileBusy || IsBusy)
        {
            return;
        }

        var analysis = Line.Analysis;
        var key = SelectedBasket.Key;
        ProgressText = "Confirmando cesta…";
        try
        {
            if (!await _main.ConfirmBasketWithWarningAsync(analysis, key).ConfigureAwait(true))
            {
                ProgressText = "Confirmação cancelada.";
                return;
            }
            var confirmed = analysis.WithConfirmedBasket(key);
            ShowBasketSelection(confirmed, key);
            _main.ShowSavedQuotationItem(confirmed, key);
            ProgressText = $"Cesta confirmada para {analysis.Line.EffectiveDisplayName}.";
        }
        catch
        {
            ProgressText = "Falha ao confirmar a cesta.";
            throw;
        }
    }

    public async Task SetAggregationMethodAsync(QuotationAggregationMethod aggregationMethod)
    {
        if (Line is null || SelectedBasket is null)
        {
            return;
        }

        if (!SelectedBasket.Source.IsManual && aggregationMethod == QuotationAggregationMethod.Mean)
        {
            return;
        }

        var basket = await EnsureManualBasketAsync(copyAutomatic: true).ConfigureAwait(true)
                     ?? throw new InvalidOperationException("Não foi possível criar a cesta manual.");
        await _quotations.SetManualBasketAggregationMethodAsync(
            basket.Id,
            aggregationMethod).ConfigureAwait(true);
        await ReloadSavedManualBasketAsync(basket.Key).ConfigureAwait(true);
    }

    public Task SetConversionFactorAsync(QuotationPriceDisplayRow row, decimal conversionFactor) =>
        SetPriceConversionAsync(row, conversionFactor, null);

    public Task SetPriceDivisorAsync(QuotationPriceDisplayRow row, decimal divisor) =>
        SetPriceConversionAsync(row, 1m, divisor);

    private async Task SetPriceConversionAsync(QuotationPriceDisplayRow row, decimal conversionFactor, decimal? divisor)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (Line is null || SelectedBasket is null || !row.IsInSelectedBasket)
        {
            throw new InvalidOperationException("Selecione um preço que pertença à cesta atual.");
        }

        _ = QuotationMoney.EffectivePrice(row.UnitPrice, conversionFactor, divisor, Line.Analysis.PriceDecimalPlaces);
        var basket = await EnsureManualBasketAsync(copyAutomatic: true).ConfigureAwait(true)
                     ?? throw new InvalidOperationException("Não foi possível criar a cesta manual.");
        if (divisor is { } divideBy)
            await _quotations.SetManualBasketPriceDivisorAsync(basket.Id, row.Id, divideBy).ConfigureAwait(true);
        else
            await _quotations.SetManualBasketConversionFactorAsync(basket.Id, row.Id, conversionFactor).ConfigureAwait(true);
        await ReloadSavedManualBasketAsync(basket.Key).ConfigureAwait(true);
        SelectedPrice = VisibleReferences.FirstOrDefault(value => value.Id == row.Id);
    }

    public async Task<QuotationManualBasket?> EnsureManualBasketAsync(bool copyAutomatic)
    {
        if (Line is null)
        {
            return null;
        }

        if (SelectedBasket?.Source is { IsManual: true, ManualBasketId: not null } manual)
        {
            return await _quotations.CreateManualCopyAsync(
                Line.Analysis,
                manual).ConfigureAwait(true);
        }

        if (copyAutomatic && SelectedBasket is not null)
        {
            var copied = await _quotations.CreateManualCopyAsync(
                Line.Analysis,
                SelectedBasket.Source).ConfigureAwait(true);
            await LoadAsync($"manual:{copied.Id:N}").ConfigureAwait(true);
            return copied;
        }

        return null;
    }

    public async Task SaveInternetDraftAsync(InternetPriceDraft draft)
    {
        await _internetPrices.SaveDraftAsync(draft).ConfigureAwait(true);
        await LoadAsync(SelectedBasket?.Key).ConfigureAwait(true);
    }

    public async Task CompleteInternetDraftAsync(
        InternetPriceDraft draft,
        Guid? basketId,
        string basketName)
    {
        var result = await _internetPrices.CompleteDraftAsync(
            _projectId,
            draft,
            basketId,
            basketName).ConfigureAwait(true);
        await ReloadSavedManualBasketAsync(result.Basket.Key).ConfigureAwait(true);
    }

    public async Task DeleteSelectedDraftAsync()
    {
        if (SelectedDraft is null)
        {
            return;
        }

        await _internetPrices.DeleteDraftAsync(SelectedDraft.Id).ConfigureAwait(true);
        await LoadAsync(SelectedBasket?.Key).ConfigureAwait(true);
    }

    public async Task DeleteSelectedInternetReferenceAsync()
    {
        if (SelectedPrice?.Source.Source != QuotationReferenceSource.InternetIncisoIII)
        {
            return;
        }

        var manualKey = SelectedBasket?.Source.IsManual == true ? SelectedBasket.Key : null;
        await _internetPrices.DeleteInternetReferenceAsync(
            _lineId,
            SelectedPrice.Id).ConfigureAwait(true);
        if (manualKey is not null) await ReloadSavedManualBasketAsync(manualKey).ConfigureAwait(true);
        else await LoadAsync().ConfigureAwait(true);
    }

    public async Task<InternetPriceEvidence> GetSelectedInternetEvidenceAsync()
    {
        if (SelectedPrice?.Source.Source != QuotationReferenceSource.InternetIncisoIII)
        {
            throw new InvalidOperationException("Selecione um preço da internet.");
        }

        var evidence = await _internetPrices.GetEvidenceAsync(_lineId).ConfigureAwait(true);
        return evidence.TryGetValue(SelectedPrice.Id, out var stored)
            ? stored
            : throw new InvalidDataException("Os prints desta referência não foram encontrados.");
    }

    public void OpenSource(QuotationPriceDisplayRow? price = null, ItemSearchDisplayRow? search = null)
    {
        var url = price?.PortalUrl ?? search?.PortalUrl;
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
    }

    public void AccessFullDocuments(
        QuotationPriceDisplayRow? price = null,
        ItemSearchDisplayRow? search = null)
    {
        if (search is not null)
        {
            _main.AccessItemDocumentsCommand.Execute(search);
        }
        else if (price is not null)
        {
            _main.AccessQuotationDocumentsCommand.Execute(
                new QuotationReferenceDisplay(price.Source));
        }
    }

    public async Task PreparePriceDocumentsAsync(QuotationPriceDisplayRow row)
    {
        SelectedPrice = row;
        await PrepareSelectedDocumentsAsync().ConfigureAwait(true);
    }

    public async Task PrepareReferenceDocumentsAsync(string referenceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(referenceId);
        if (Line is null)
        {
            await LoadAsync().ConfigureAwait(true);
        }

        var reference = References.FirstOrDefault(value =>
            string.Equals(value.Id, referenceId, StringComparison.Ordinal));
        if (reference is null)
        {
            throw new InvalidOperationException(
                "A referência selecionada não está mais disponível neste item.");
        }

        SelectedReference = reference;
        SelectedPrice = VisibleReferences.FirstOrDefault(value =>
            string.Equals(value.Id, referenceId, StringComparison.Ordinal));
        await PrepareSelectedDocumentsAsync().ConfigureAwait(true);
    }

    public async Task PrepareSearchDocumentsAsync(ItemSearchDisplayRow row)
    {
        if (Line is null)
        {
            return;
        }

        SelectedSearchRow = row;
        var expressions = BuildExpressions(
            Line.Line,
            row.Item.Description,
            row.Source.MatchedSearchText);
        await PreparePncpDocumentsAsync(
                PncpContractKey.FromContract(row.Contract),
                row.Item.ItemNumber,
                expressions)
            .ConfigureAwait(true);
    }

    public async Task PrepareSelectedDocumentsAsync()
    {
        var reference = SelectedReference;
        if (reference is null || Line is null)
        {
            return;
        }

        if (reference.Source.Source == QuotationReferenceSource.InternetIncisoIII)
        {
            IsBusy = true;
            DocumentThumbnails.Clear();
            RelevantPdfPath = null;
            try
            {
                var evidence = await _internetPrices.GetEvidenceAsync(_lineId).ConfigureAwait(true);
                if (!evidence.TryGetValue(reference.Id, out var stored))
                {
                    throw new InvalidDataException("Os prints desta referência não foram encontrados.");
                }

                DocumentThumbnails.Add(new DocumentThumbnailDisplay(
                    "Print do preço",
                    CreateBitmap(await _evidenceStore.ReadVerifiedAsync(stored.PriceImage).ConfigureAwait(true))));
                DocumentThumbnails.Add(new DocumentThumbnailDisplay(
                    "Print do CNPJ",
                    CreateBitmap(await _evidenceStore.ReadVerifiedAsync(stored.TaxIdImage).ConfigureAwait(true))));
                DocumentSummary = "Referência do Inciso III: dois prints íntegros disponíveis.";
            }
            finally
            {
                IsBusy = false;
            }

            return;
        }

        if (!PncpContractKey.TryParse(
                reference.Source.ContractId,
                reference.Source.PortalUrl,
                out var contract) ||
            contract is null)
        {
            throw new InvalidOperationException("A contratação PNCP não pôde ser identificada.");
        }

        await PreparePncpDocumentsAsync(
                contract,
                reference.Source.ItemNumber,
                BuildExpressions(
                    Line.Line,
                    reference.Source.ItemDescription,
                    reference.Source.MatchedSearchText))
            .ConfigureAwait(true);
    }

    public void OpenRelevantPdf()
    {
        if (CanOpenRelevantPdf)
        {
            Process.Start(new ProcessStartInfo(RelevantPdfPath!) { UseShellExecute = true });
        }
    }

    public void PauseAutomation() => _main.CancelQuotationAutomationCommand.Execute(null);
    public void ResumeAutomation() => _main.ResumeQuotationAutomationCommand.Execute(null);

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Interlocked.Increment(ref _searchGeneration);
        _main.TimedQuotationProgressChanged -= OnTimedProgress;
        _main.PropertyChanged -= OnMainPropertyChanged;
        _searchCancellation?.Cancel();
        _summaryCancellation?.Cancel();
        if (_workspace is not null && !string.IsNullOrWhiteSpace(SearchText))
        {
            try
            {
                var value = SearchDefinitionChanged && _workspace.Checkpoint.ContractsExamined > 0
                    ? _workspace with
                    {
                        MinimumUnitPrice = ParseOptionalDecimal(MinimumPriceText, "preço mínimo"),
                        MaximumUnitPrice = ParseOptionalDecimal(MaximumPriceText, "preço máximo"),
                        BatchCount = BatchCount
                    }
                    : BuildWorkspace();
                await _itemSearch.SavePreferencesAsync(value).ConfigureAwait(false);
            }
            catch
            {
                // O checkpoint de cada contrato já foi persistido. Falha ao salvar
                // apenas preferências visuais não deve impedir o fechamento.
            }
        }

        _searchCancellation?.Dispose();
        _summaryCancellation?.Dispose();
        _searchResultBuffer.Dispose();
    }

    private async Task PreparePncpDocumentsAsync(
        PncpContractKey contract,
        long itemNumber,
        IReadOnlyList<string> expressions)
    {
        IsBusy = true;
        DocumentThumbnails.Clear();
        RelevantPdfPath = null;
        try
        {
            var previewFolder = Path.Combine(_dataFolder, "document-preview");
            Directory.CreateDirectory(previewFolder);
            var destination = Path.Combine(
                previewFolder,
                $"{contract.PncpId.Replace('/', '_')}_{itemNumber}_relevantes.pdf");
            var progress = new Progress<DocumentProcessingProgress>(value =>
                DocumentSummary = value.Message);
            var result = await _relevantPages.CreateAsync(
                contract,
                expressions,
                destination,
                progress).ConfigureAwait(true);
            RelevantPdfPath = result.OutputPath;
            DocumentSummary =
                $"{result.MatchedPageCount:N0} página(s) relevante(s), " +
                $"{result.OccurrenceCount:N0} ocorrência(s), " +
                $"{result.Warnings.Count:N0} aviso(s).";
            if (result.OutputPath is null)
            {
                return;
            }

            var thumbnails = Math.Min(result.MatchedPageCount, 24);
            for (var page = 1; page <= thumbnails; page++)
            {
                var rendered = await _rasterizer.RenderAsync(
                    result.OutputPath,
                    page,
                    dpi: 110).ConfigureAwait(true);
                DocumentThumbnails.Add(new DocumentThumbnailDisplay(
                    $"Página relevante {page:N0}",
                    CreateBitmap(rendered.PngBytes)));
            }

            if (result.MatchedPageCount > thumbnails)
            {
                DocumentSummary += $" Miniaturas: primeiras {thumbnails:N0} páginas; abra o PDF para ver todas.";
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void OnTimedProgress(TimedQuotationProgress value)
    {
        UpdateProgress(value);
        if (value.UpdatedLineId == _lineId &&
            DateTimeOffset.UtcNow - _lastRefresh >= TimeSpan.FromMilliseconds(350))
        {
            _ = LoadAsync(SelectedBasket?.Key);
        }
    }

    private void UpdateProgress(TimedQuotationProgress? value)
    {
        if (value is null)
        {
            ProgressText = Line is null
                ? "Nenhuma atualização de automação recebida nesta sessão."
                : $"Automação: {Line.AutomationStatus} · {Line.AutomationMessage}";
            return;
        }

        ProgressText =
            $"Tempo {value.ActiveElapsed:hh\\:mm\\:ss} · restante {value.Remaining:hh\\:mm\\:ss} · " +
            $"lote {value.BatchNumber:N0}, contrato {value.ContractInBatch:N0}/{value.ContractsInBatch:N0} · " +
            $"{value.UniqueContractsProcessed:N0} contratos únicos · listas locais " +
            $"{value.ItemListsFromCache:N0} · " +
            $"{value.MatchedItems:N0} correspondências · {value.RevealedPrices:N0} preços · " +
            $"resolvidos {value.ResolvedItems:N0} · " +
            $"prompt global: {value.CurrentContractPrompt}";
    }

    private void RebuildVisibleReferences()
    {
        if (Line is null)
        {
            return;
        }

        var selectedIds = SelectedBasket?.Source.References
            .Select(reference => reference.Id)
            .ToHashSet(StringComparer.Ordinal) ?? [];
        var selectedPrices = SelectedBasket?.Source.PriceEntries
            .ToDictionary(entry => entry.Reference.Id, StringComparer.Ordinal) ?? [];
        var marked = selectedPrices.Values.ToArray();
        var validity = QuotationMoney.EvaluatePriceGroup(
            marked.Select(entry => entry.EffectiveUnitPrice).ToArray(), Line.Analysis.PriceDecimalPlaces);
        var validMarkedIds = marked.Where((_, index) => validity[index])
            .Select(entry => entry.Reference.Id).ToHashSet(StringComparer.Ordinal);
        var selectedId = SelectedPrice?.Id;
        VisibleReferences.Clear();
        foreach (var reference in Line.Analysis.References)
        {
            var inBasket = selectedIds.Contains(reference.Id);
            var visible = ReferenceScope switch
            {
                ReferenceViewScope.InBasket => inBasket,
                ReferenceViewScope.EligibleOutsideBasket =>
                    !inBasket && reference.State == QuotationReferenceState.Eligible,
                ReferenceViewScope.RejectedOrDuplicate =>
                    reference.State != QuotationReferenceState.Eligible,
                _ => true
            };
            if (visible)
            {
                selectedPrices.TryGetValue(reference.Id, out var price);
                var row = new QuotationPriceDisplayRow(
                    reference,
                    inBasket,
                    price?.ConversionFactor ?? 1m,
                    price?.EffectiveUnitPrice,
                    Line.Analysis.PriceDecimalPlaces,
                    price?.PriceDivisor);
                row.IsValidInMarkedGroup = inBasket && validMarkedIds.Contains(row.Id);
                VisibleReferences.Add(row);
            }
        }

        SelectedPrice = VisibleReferences.FirstOrDefault(row => row.Id == selectedId) ??
                        VisibleReferences.FirstOrDefault();
        OnPropertyChanged(nameof(ReferenceScopeSummary));
    }

    private QuotationItemSearchWorkspace CreateSeedWorkspace(ItemSearchPromptSlot slot)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        return new QuotationItemSearchWorkspace
        {
            LineId = _lineId,
            Slot = slot,
            SearchText = GetPromptText(slot),
            GeoFilter = SearchGeoFilter.All,
            StartDate = DataWindow.Start(today),
            EndDate = today,
            Sort = SearchSort.Nearest,
            BatchCount = ItemSearchDefaults.InitialBatchCount
        };
    }

    private string GetPromptText(ItemSearchPromptSlot slot) => slot switch
    {
        ItemSearchPromptSlot.Restrictive =>
            Line?.Line.PromptSet?.RestrictiveText ?? Line?.Line.SearchText ?? string.Empty,
        ItemSearchPromptSlot.Intermediate =>
            Line?.Line.PromptSet?.IntermediateText ?? string.Empty,
        ItemSearchPromptSlot.Broad =>
            Line?.Line.PromptSet?.BroadText ?? string.Empty,
        _ => string.Empty
    };

    private QuotationItemSearchWorkspace BuildWorkspace()
    {
        var (start, end) = ResolveDateRange();
        var (minimum, maximum) = ParsePriceRange();
        return (_workspace ?? CreateSeedWorkspace(SelectedPromptSlot)) with
        {
            LineId = _lineId,
            Slot = SelectedPromptSlot,
            SearchText = SearchText.Trim(),
            GeoFilter = SelectedGeoFilter,
            StartDate = start,
            EndDate = end,
            Sort = SelectedSortOption.Value,
            MinimumUnitPrice = minimum,
            MaximumUnitPrice = maximum,
            BatchCount = BatchCount,
            UpdatedAt = DateTimeOffset.UtcNow
        };
    }

    private void ApplyWorkspace(QuotationItemSearchState state, bool replaceRows = true)
    {
        _displayedSearch = null;
        _requestedVisibleReport = null;
        _workspace = state.Workspace;
        SearchText = state.Workspace.SearchText;
        SelectedGeoFilter = GeoFilters.FirstOrDefault(value =>
                                value.Kind == state.Workspace.GeoFilter.Kind &&
                                string.Equals(
                                    value.Uf,
                                    state.Workspace.GeoFilter.Uf,
                                    StringComparison.OrdinalIgnoreCase)) ??
                            SearchGeoFilter.All;
        SelectedSortOption = SortOptions.First(value => value.Value == state.Workspace.Sort);
        ApplyDateRange(state.Workspace.StartDate, state.Workspace.EndDate);
        MinimumPriceText = state.Workspace.MinimumUnitPrice?.ToString("N4") ?? string.Empty;
        MaximumPriceText = state.Workspace.MaximumUnitPrice?.ToString("N4") ?? string.Empty;
        BatchCount = state.Workspace.BatchCount;
        if (replaceRows)
        {
            _searchResultBuffer.Clear();
            SearchRows.Clear();
            _searchRowKeys.Clear();
        }

        AppendSearchRows(state.Rows);
        SearchSummary = state.Workspace.Checkpoint.ContractsExamined == 0
            ? "Pesquisa ainda não iniciada neste prompt."
            : $"{state.Workspace.StatusMessage} Retomada disponível após " +
              $"{state.Workspace.Checkpoint.ContractsExamined:N0} contratação(ões); " +
              $"{SearchRows.Count:N0} linha(s) visível(is).";
    }

    private void AppendSearchRows(IEnumerable<ItemSearchRow> rows)
    {
        foreach (var row in rows.Select(value => new ItemSearchDisplayRow(value)))
        {
            if (_searchRowKeys.Add(RowKey(row)))
            {
                SearchRows.Add(row);
            }
        }
    }

    private void QueueSearchRows(IReadOnlyList<ItemSearchRow> rows)
    {
        var pending = new List<ItemSearchDisplayRow>(rows.Count);
        foreach (var row in rows.Select(value => new ItemSearchDisplayRow(value)))
        {
            if (_searchRowKeys.Add(RowKey(row)))
            {
                pending.Add(row);
            }
        }

        _searchResultBuffer.Enqueue(pending);
    }

    private void StartDeferredSummary(QuotationItemSearchWorkspace workspace)
    {
        _summaryCancellation?.Cancel();
        _summaryCancellation?.Dispose();
        _summaryCancellation = new CancellationTokenSource();
        var generation = Interlocked.Increment(ref _summaryGeneration);
        _ = RefreshDeferredSummaryAsync(workspace, generation, _summaryCancellation.Token);
    }

    private async Task RefreshDeferredSummaryAsync(
        QuotationItemSearchWorkspace workspace,
        int generation,
        CancellationToken cancellationToken)
    {
        try
        {
            SearchSummary += " Refinando a contagem exata em baixa prioridade…";
            var local = await _itemSearch.GetDeferredLocalSummaryAsync(workspace, cancellationToken)
                .ConfigureAwait(true);
            if (generation != Volatile.Read(ref _summaryGeneration) || _disposed)
            {
                return;
            }

            SearchSummary =
                $"{local.CandidateContracts:N0} contratação(ões) candidatas; " +
                $"{local.CachedMatchingItems:N0} item(ns) parcial(is) no cache; " +
                $"{local.CachedItemsWithActivePrices:N0} com preço parcial no cache. " +
                $"{SearchRows.Count:N0} linha(s) visível(is).";
        }
        catch (OperationCanceledException)
        {
            // Uma nova pesquisa ou o fechamento da janela tornou este total obsoleto.
        }
        catch (Exception)
        {
            if (generation == Volatile.Read(ref _summaryGeneration) && !_disposed)
            {
                SearchSummary += " A contagem exata não pôde ser refinada; os resultados foram preservados.";
            }
        }
    }

    private static string RowKey(ItemSearchDisplayRow row) =>
        $"{row.Contract.PncpId}|{row.Item.ItemNumber}|{row.Result?.ResultSequence ?? 0}";

    private static bool HasSameDefinition(
        QuotationItemSearchWorkspace left,
        QuotationItemSearchWorkspace right) =>
        string.Equals(
            SearchParser.Normalize(left.SearchText),
            SearchParser.Normalize(right.SearchText),
            StringComparison.Ordinal) &&
        left.GeoFilter.Kind == right.GeoFilter.Kind &&
        string.Equals(left.GeoFilter.Uf, right.GeoFilter.Uf, StringComparison.OrdinalIgnoreCase) &&
        left.StartDate == right.StartDate &&
        left.EndDate == right.EndDate &&
        left.Sort == right.Sort;

    private void ApplyDateRange(DateOnly start, DateOnly end)
    {
        CustomStartDate = start.ToDateTime(TimeOnly.MinValue);
        CustomEndDate = end.ToDateTime(TimeOnly.MinValue);
        var today = DateOnly.FromDateTime(DateTime.Today);
        SelectedDateRange = DateRanges.FirstOrDefault(value =>
                                !value.IsCustom && end == today && value.Start(today) == start) ??
                            DateRanges.Single(value => value.IsCustom);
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

        if (decimal.TryParse(text, NumberStyles.Number, CultureInfo.CurrentCulture, out var value) ||
            decimal.TryParse(
                text.Replace(',', '.'),
                NumberStyles.Number,
                CultureInfo.InvariantCulture,
                out value))
        {
            return value;
        }

        throw new ArgumentException($"Informe um {label} válido.");
    }

    private void RefreshSweetCodeSuggestions()
    {
        SelectedSweetCode = SweetCodeEnabled
            ? SweetCodeExpressions.FirstOrDefault(expression =>
                SearchParser.Normalize(expression).Contains(
                    SearchParser.Normalize(SearchText),
                    StringComparison.Ordinal))
            : null;
    }

    private string NextManualName()
    {
        var names = Baskets.Where(item => item.Source.IsManual)
            .Select(item => item.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var number = 1; ; number++)
        {
            var value = $"Manual {number:N0}";
            if (!names.Contains(value))
            {
                return value;
            }
        }
    }

    private static IReadOnlyList<string> BuildExpressions(
        QuotationLine line,
        string itemDescription,
        string matchedSearchText)
    {
        var values = new[]
        {
            line.Description,
            itemDescription,
            line.PromptSet?.RestrictiveText,
            line.PromptSet?.IntermediateText,
            line.PromptSet?.BroadText,
            matchedSearchText
        }
        .Where(value => !string.IsNullOrWhiteSpace(value))
        .Select(value => value!.Trim())
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();
        var stopWords = new HashSet<string>(StringComparer.Ordinal)
        {
            "para", "com", "sem", "tipo", "modelo", "unidade", "pacote", "caixa",
            "produto", "material", "conforme", "mínimo", "maximo"
        };
        var basicTerms = values
            .SelectMany(value =>
            {
                try
                {
                    return SearchParser.Parse(value).PositiveText
                        .Split(' ', StringSplitOptions.RemoveEmptyEntries);
                }
                catch (FormatException)
                {
                    return value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                }
            })
            .Select(SearchParser.Normalize)
            .Where(term => term.Length >= 4 && !stopWords.Contains(term))
            .Distinct(StringComparer.Ordinal)
            .Take(6);
        values.AddRange(basicTerms);
        return values.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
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

    private static BitmapImage CreateBitmap(ReadOnlyMemory<byte> bytes)
    {
        var image = new BitmapImage();
        using var stream = new MemoryStream(bytes.ToArray());
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelWidth = 720;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }
}

public sealed record DocumentThumbnailDisplay(string Caption, BitmapImage Image);
