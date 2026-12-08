using System.Text.Json;
using System.Xml.Linq;
using PNCPKing.App.Services;
using PNCPKing.App.ViewModels;

namespace PNCPKing.Tests;

public sealed class UiBindingTests
{
    [Fact]
    public void FullPriceTransferHasSeparateCommandsFromRecoveryAndIncrementalUpdates()
    {
        var document = LoadView("MainWindow.xaml");
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var menus = document.Descendants(presentation + "MenuItem").ToArray();
        var export = Assert.Single(menus, element => element.Attribute("Command")?.Value == "{Binding ExportPriceDatabaseCommand}");
        var import = Assert.Single(menus, element => element.Attribute("Command")?.Value == "{Binding ImportPriceDatabaseCommand}");
        Assert.Contains("base completa de preços", export.Attribute("Header")!.Value);
        Assert.Contains("base completa de preços", import.Attribute("Header")!.Value);
        foreach (var command in new[] { "ExportBackupCommand", "ImportBackupCommand", "ExportUpdatesCommand", "ImportUpdatesCommand" })
            Assert.Single(menus, element => element.Attribute("Command")?.Value == $"{{Binding {command}}}");
    }
    [Fact]
    public void QuotationPrices_ExposeHomologationAndPublicationAsSeparateColumns()
    {
        var document = LoadView("QuotationItemWindow.xaml");
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        var grid = Assert.Single(document.Descendants(presentation + "DataGrid"),
            element => element.Attribute(xaml + "Name")?.Value == "PriceGrid");
        var columns = grid.Descendants(presentation + "DataGridTextColumn").ToArray();
        Assert.Contains(columns, column =>
            column.Attribute("Header")?.Value == "Homologação/obtenção" &&
            column.Attribute("Binding")?.Value == "{Binding ResultDate, StringFormat=dd/MM/yyyy}");
        Assert.Contains(columns, column =>
            column.Attribute("Header")?.Value == "Publicação/captura" &&
            column.Attribute("Binding")?.Value == "{Binding PublicationDate, StringFormat=dd/MM/yyyy}");
    }

    [Theory]
    [InlineData("MainWindow.xaml", "SelectedBasketReferencesGrid")]
    [InlineData("QuotationItemWindow.xaml", "PriceGrid")]
    public void QuotationPriceGrids_ShowConversionAndOfferBothOperations(string viewName, string gridName)
    {
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        XNamespace services = "clr-namespace:PNCPKing.App.Services";
        var grid = Assert.Single(LoadView(viewName).Descendants(presentation + "DataGrid"),
            element => (string?)element.Attribute(xaml + "Name") == gridName);
        var column = Assert.Single(grid.Descendants(presentation + "DataGridTextColumn"),
            element => (string?)element.Attribute("Header") == "Conversão");
        Assert.Equal($"{{Binding {nameof(QuotationPriceDisplayRow.PriceConversionText)}}}", (string?)column.Attribute("Binding"));
        Assert.Equal("PriceDivisorText", (string?)column.Attribute(services + "DataGridColumnLayoutService.Key"));

        var menu = Assert.Single(grid.Descendants(presentation + "ContextMenu"));
        foreach (var action in new[] { "Dividir preço por", "Multiplicar preço por", "Restaurar preço original" })
        {
            var entry = Assert.Single(menu.Elements(presentation + "MenuItem"), element => (string?)element.Attribute("Header") == action);
            Assert.False(string.IsNullOrWhiteSpace((string?)entry.Attribute("Click")));
        }
    }

    [Fact]
    public void GitHubUpdateIsSeparateFromPncpSynchronization()
    {
        var document = LoadView("MainWindow.xaml");
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var buttons = document.Descendants(presentation + "Button").ToArray();
        var update = Assert.Single(buttons, b => b.Attribute("Content")?.Value == "Atualizar pelo GitHub");
        Assert.Equal("{Binding GitHubUpdateCommand}", update.Attribute("Command")?.Value);
        Assert.Contains(update.Parent!.Elements(presentation + "Button"), b => b.Attribute("Content")?.Value == "Opções ▾");
        Assert.Contains(buttons, b => b.Attribute("Content")?.Value == "Atualizar" && b.Attribute("Command")?.Value == "{Binding StartSyncCommand}");
    }

    [Fact]
    public void MainSearch_ExposesHealthExhaustionAndPersistentPriceGestures()
    {
        var document = LoadView("MainWindow.xaml");
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

        var healthBindings = document.Descendants(presentation + "TextBlock")
            .Select(element => element.Attribute("Text")?.Value ?? string.Empty)
            .Where(value => value.Contains("IndicatorText", StringComparison.Ordinal))
            .ToArray();
        Assert.Contains(healthBindings, value => value.Contains("InterfaceIndicatorText", StringComparison.Ordinal));
        Assert.Contains(healthBindings, value => value.Contains("PncpIndicatorText", StringComparison.Ordinal));
        var healthTooltips = document.Descendants(presentation + "Border")
            .Select(element => element.Attribute("ToolTip")?.Value ?? string.Empty)
            .Where(value => value.Contains("IndicatorDetails", StringComparison.Ordinal))
            .ToArray();
        Assert.Contains(healthTooltips, value => value.Contains("InterfaceIndicatorDetails", StringComparison.Ordinal));
        Assert.Contains(healthTooltips, value => value.Contains("PncpIndicatorDetails", StringComparison.Ordinal));

        Assert.DoesNotContain(document.Descendants(presentation + "CheckBox"),
            element => element.Attribute("Content")?.Value == "Esgotar pela API");
        Assert.DoesNotContain(document.Descendants(presentation + "Button"),
            element => element.Attribute("Content")?.Value == "Ampliar pela API");

        var grid = Assert.Single(
            document.Descendants(presentation + "DataGrid"),
            element => element.Attribute("Name")?.Value == "ItemResultsGrid" ||
                       element.Attribute(XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml"))?.Value ==
                       "ItemResultsGrid");
        Assert.Equal("GridReader", grid.Parent!.Name.LocalName);
        Assert.Equal("ItemResultsReader", grid.Parent.Attribute(XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml"))?.Value);
        Assert.Contains("triplo clique", grid.Attribute("ToolTip")?.Value ?? string.Empty);
        Assert.Contains("1 segundo", grid.Attribute("ToolTip")?.Value ?? string.Empty);
        Assert.Contains("clique direito", grid.Attribute("ToolTip")?.Value ?? string.Empty);
        Assert.Contains(
            grid.Descendants(presentation + "DataGridTextColumn"),
            column => column.Attribute("Binding")?.Value.Contains("RetentionMarker", StringComparison.Ordinal) == true);

        var basketButton = Assert.Single(
            document.Descendants(presentation + "Button"),
            element => element.Attribute("Click")?.Value == "CreateManualBasket_Click");
        Assert.Contains("ManualBasketButtonText", basketButton.Attribute("Content")?.Value ?? string.Empty);
        Assert.Contains("HasSelectedBasketPrices", basketButton.Attribute("IsEnabled")?.Value ?? string.Empty);
    }

    [Fact]
    public void StartupOverlay_BlocksTheWholeWindowWithoutDisablingTheContentTree()
    {
        var document = LoadView("MainWindow.xaml");
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var rootGrid = Assert.Single(document.Root!.Elements(presentation + "Grid"));
        var contentGrid = Assert.Single(rootGrid.Elements(presentation + "Grid"), element =>
            element.Attribute("Margin")?.Value == "10");
        var overlay = Assert.Single(rootGrid.Elements(presentation + "Grid"), element =>
            element.Attribute("Visibility")?.Value.Contains("IsInitializing", StringComparison.Ordinal) == true);

        Assert.Null(contentGrid.Attribute("IsEnabled"));
        Assert.False(string.IsNullOrWhiteSpace(overlay.Attribute("Background")?.Value));
        Assert.Equal("100", overlay.Attribute("Panel.ZIndex")?.Value);
        Assert.Equal("Cycle", overlay.Attribute("KeyboardNavigation.TabNavigation")?.Value);
        Assert.Equal("True", overlay.Attribute("FocusManager.IsFocusScope")?.Value);
        Assert.Contains(overlay.Descendants(presentation + "Button"), button =>
            button.Attribute("Command")?.Value.Contains("CancelStartupCommand", StringComparison.Ordinal) == true);
    }

    [Fact]
    public void QuotationItemSearchProgress_IsBoundOneWay()
    {
        var xamlPath = Path.Combine(
            AppContext.BaseDirectory,
            "Views",
            "QuotationItemWindow.xaml");
        var document = XDocument.Load(xamlPath);
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

        var progressBar = Assert.Single(
            document.Descendants(presentation + "ProgressBar"),
            element =>
                element.Attribute("Value")?.Value.Contains(
                    "SearchProgress",
                    StringComparison.Ordinal) == true);
        var binding = Assert.IsType<XAttribute>(progressBar.Attribute("Value")).Value;

        Assert.Contains("Mode=OneWay", binding.Replace(" ", string.Empty));
    }

    [Fact]
    public void ContractExactCount_IsExposedAsExplicitCancelableCommands()
    {
        var xamlPath = Path.Combine(AppContext.BaseDirectory, "Views", "MainWindow.xaml");
        var document = XDocument.Load(xamlPath);
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var buttons = document.Descendants(presentation + "Button").ToArray();

        Assert.Contains(buttons, element =>
            element.Attribute("Command")?.Value.Contains(
                "CalculateExactContractCountCommand",
                StringComparison.Ordinal) == true);
        Assert.Contains(buttons, element =>
            element.Attribute("Command")?.Value.Contains(
                "CancelExactContractCountCommand",
                StringComparison.Ordinal) == true);
    }

    [Fact]
    public void CatalogDefaultFlag_IsReadOnlyOneWay()
    {
        var document = LoadView("CatalogDictionaryWindow.xaml");
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var column = Assert.Single(
            document.Descendants(presentation + "DataGridCheckBoxColumn"),
            element => element.Attribute("Header")?.Value == "Padrão");

        Assert.Equal("True", column.Attribute("IsReadOnly")?.Value);
        Assert.Contains("Mode=OneWay", column.Attribute("Binding")?.Value.Replace(" ", string.Empty));
    }

    [Fact]
    public void QuotationCapturedFlags_AreReadOnlyOneWay()
    {
        var document = LoadView("QuotationItemWindow.xaml");
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var columns = document.Descendants(presentation + "DataGridCheckBoxColumn")
            .Where(element => element.Attribute("Header")?.Value.EndsWith("capturado", StringComparison.Ordinal) == true)
            .ToArray();

        Assert.Equal(2, columns.Length);
        Assert.All(columns, column =>
        {
            Assert.Equal("True", column.Attribute("IsReadOnly")?.Value);
            Assert.Contains("Mode=OneWay", column.Attribute("Binding")?.Value.Replace(" ", string.Empty));
        });
    }

    [Fact]
    public void MainWindow_UsesContextualContractsPanelAndCompactMaintenanceMenus()
    {
        var document = LoadView("MainWindow.xaml");
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var root = document.Root!;

        Assert.Equal("800", root.Attribute("MinWidth")?.Value);
        Assert.Equal("520", root.Attribute("MinHeight")?.Value);
        Assert.DoesNotContain(
            document.Descendants(presentation + "TabItem"),
            element => element.Attribute("Header")?.Value == "Contratações e cache permanente");
        Assert.Contains(
            document.Descendants(presentation + "Button"),
            element => element.Attribute("Command")?.Value.Contains(
                "ToggleContractsPanelCommand",
                StringComparison.Ordinal) == true);
        Assert.Contains(
            document.Descendants(presentation + "Button"),
            element => element.Attribute("Command")?.Value.Contains(
                "ToggleMaintenancePanelCommand",
                StringComparison.Ordinal) == true);
        Assert.Contains(
            document.Descendants(presentation + "TabControl"),
            element => element.Attribute("SelectedValue")?.Value.Contains(
                "SelectedResultsWorkspace",
                StringComparison.Ordinal) == true);

        Assert.Contains(
            document.Descendants(presentation + "Button"),
            element => element.Attribute("Content")?.Value == "Opções ▾");
    }

    [Fact]
    public void MainWindow_ManualCatalogUpdate_IsInsideMaintenancePanel()
    {
        var document = LoadView("MainWindow.xaml");
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var selector = Assert.Single(
            document.Descendants(presentation + "TextBlock"),
            element => element.Attribute("Text")?.Value == "Atualização manual");
        Assert.Contains(selector.Ancestors(presentation + "Border"), border =>
            border.Attribute("Visibility")?.Value.Contains(
                "IsMaintenancePanelOpen",
                StringComparison.Ordinal) == true);
        Assert.Contains(selector.Ancestors(presentation + "Border").SelectMany(border => border.Descendants()),
            element => element.Name == presentation + "Button" &&
                       element.Attribute("Command")?.Value.Contains(
                           "UpdateCatalogCommand",
                           StringComparison.Ordinal) == true);
    }

    [Fact]
    public void MainWindowUsesOneManualUpdateAndKeepsFullBackup()
    {
        var document = LoadView("MainWindow.xaml");
        var bindings = document.Descendants().Select(e => e.Attribute("Command")?.Value).Where(s => s is not null).ToArray();
        Assert.Contains("{Binding StartSyncCommand}", bindings);
        Assert.Contains("{Binding ExportBackupCommand}", bindings);
        Assert.Contains("{Binding ExportUpdatesCommand}", bindings);
        Assert.Contains("{Binding ImportUpdatesCommand}", bindings);
        Assert.DoesNotContain("{Binding ToggleAggressiveNationalPriceIndexCommand}", bindings);
        Assert.DoesNotContain("{Binding ToggleAggressivePriceCacheCommand}", bindings);
    }

    [Fact]
    public void AppSettings_CatalogRefreshIsManualIncludingOldAuthorizations()
    {
        var legacy = JsonSerializer.Deserialize<AppSettings>("""
            {
              "DataFolder": "D:\\PNCP",
              "IsConfigured": true,
              "SettingsVersion": 3
            }
            """);

        Assert.NotNull(legacy);
        Assert.Equal(0, legacy.EffectiveCatalogRefreshIntervalDays);
        Assert.Equal(0, AppSettings.NormalizeCatalogRefreshIntervalDays(-1));
        Assert.Equal(0, AppSettings.NormalizeCatalogRefreshIntervalDays(30));
        Assert.Equal(0, AppSettings.NormalizeCatalogRefreshIntervalDays(0));
        Assert.Equal(0, AppSettings.NormalizeCatalogRefreshIntervalDays(2));
        Assert.Equal(0, AppSettings.NormalizeCatalogRefreshIntervalDays(15));
    }

    [Fact]
    public void AppSettings_DesktopShortcutDefaultsToEnabledAndPersistsDisabled()
    {
        var legacy = JsonSerializer.Deserialize<AppSettings>("""
            {
              "DataFolder": "D:\\PNCP",
              "IsConfigured": true,
              "SettingsVersion": 4
            }
            """);

        Assert.NotNull(legacy);
        Assert.True(legacy.EffectiveDesktopShortcutEnabled);
        Assert.Equal(5, AppSettings.CurrentVersion);

        var disabledJson = JsonSerializer.Serialize(legacy with
        {
            SettingsVersion = AppSettings.CurrentVersion,
            DesktopShortcutEnabled = false
        });
        var disabled = JsonSerializer.Deserialize<AppSettings>(disabledJson);

        Assert.NotNull(disabled);
        Assert.False(disabled.DesktopShortcutEnabled);
        Assert.False(disabled.EffectiveDesktopShortcutEnabled);
    }

    [Fact]
    public void DesktopShortcutService_DisabledRemovesOnlyManagedShortcut()
    {
        var desktop = Path.Combine(
            Path.GetTempPath(),
            $"pncpking-shortcut-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(desktop);
        try
        {
            var service = new DesktopShortcutService(desktop, () => "ignored.exe");
            var unrelated = Path.Combine(desktop, "Outro atalho.lnk");
            File.WriteAllText(service.ShortcutPath, "atalho gerenciado");
            File.WriteAllText(unrelated, "preservar");

            service.Apply(enabled: false);

            Assert.False(File.Exists(service.ShortcutPath));
            Assert.True(File.Exists(unrelated));
        }
        finally
        {
            Directory.Delete(desktop, recursive: true);
        }
    }

    [Fact]
    public void MainWindow_UsesPncpKingBrandingAndSingleOptionsMenu()
    {
        var document = LoadView("MainWindow.xaml");
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var root = document.Root!;
        const string logoPath = "/PNCPKing;component/Assets/Branding/PNCPKingLogo.png";

        Assert.Equal(logoPath, root.Attribute("Icon")?.Value);
        Assert.Equal(
            2,
            document.Descendants(presentation + "Image")
                .Count(element => element.Attribute("Source")?.Value == logoPath));
        Assert.DoesNotContain(
            document.Descendants(presentation + "TextBlock"),
            element => element.Attribute("Text")?.Value == "PNCP King");

        var optionsButton = Assert.Single(
            document.Descendants(presentation + "Button"),
            element => element.Attribute("Content")?.Value == "Opções ▾");
        Assert.Equal("DropdownMenu_Click", optionsButton.Attribute("Click")?.Value);
        var menu = Assert.Single(optionsButton.Descendants(presentation + "ContextMenu"));
        Assert.Contains(
            "PlacementTarget.DataContext",
            Assert.IsType<XAttribute>(menu.Attribute("DataContext")).Value);

        var expectedGroups = new Dictionary<string, string[]>
        {
            ["_Arquivo"] = [
                "{Binding ExportUpdatesCommand}", "{Binding ImportUpdatesCommand}",
                "{Binding CompactDatabaseCommand}",
                "{Binding ExportPriceDatabaseCommand}", "{Binding ImportPriceDatabaseCommand}",
                "{Binding ExportBackupCommand}",
                "{Binding ImportBackupCommand}"
            ],
            ["_Diagnóstico"] = [
                "{Binding OpenDiagnosticLogsCommand}",
                "{Binding SendLastDiagnosticErrorCommand}",
                "{Binding ExportPerformanceReportCommand}",
                "{Binding ComparePerformanceReportCommand}",
                "{Binding EvaluatePcCommand}"
            ],
            ["_Limpeza"] = [
                "{Binding ClearCacheCommand}",
                "{Binding ClearDocumentCacheCommand}",
                "{Binding ClearBackupRecoveriesCommand}"
            ]
        };
        foreach (var expectedGroup in expectedGroups)
        {
            var group = Assert.Single(
                menu.Elements(presentation + "MenuItem"),
                element => element.Attribute("Header")?.Value == expectedGroup.Key);
            Assert.Equal(
                expectedGroup.Value,
                group.Elements(presentation + "MenuItem")
                    .Select(element => Assert.IsType<XAttribute>(element.Attribute("Command")).Value)
                    .ToArray());
        }

        var shortcut = Assert.Single(
            menu.Elements(presentation + "MenuItem"),
            element => element.Attribute("Header")?.Value == "Atalho na área de trabalho");
        Assert.Equal("True", shortcut.Attribute("IsCheckable")?.Value);
        Assert.Contains(
            "IsDesktopShortcutEnabled",
            Assert.IsType<XAttribute>(shortcut.Attribute("IsChecked")).Value);
        Assert.Equal(
            "{Binding ToggleDesktopShortcutCommand}",
            shortcut.Attribute("Command")?.Value);
        Assert.Single(menu.Elements(presentation + "Separator"));
    }

    [Fact]
    public void MedicationMode_HasCheckableMenuAndMonetaryColumnsKeepNumericSorting()
    {
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var document = LoadView("MainWindow.xaml");
        var menu = Assert.Single(document.Descendants(presentation + "MenuItem"),
            element => element.Attribute("Command")?.Value == "{Binding ToggleQuotationMedicationCommand}");
        Assert.Equal("True", menu.Attribute("IsCheckable")?.Value);
        Assert.Equal("{Binding IsMedicationQuotation, Mode=OneWay}", menu.Attribute("IsChecked")?.Value);
        foreach (var view in new[] { document, LoadView("QuotationItemWindow.xaml") })
        {
            foreach (var property in new[] { "EffectiveUnitPrice", "AdoptedPrice", "MinimumPrice", "MaximumPrice" })
            {
                var column = Assert.Single(view.Descendants(presentation + "DataGridTextColumn"),
                    element => element.Attribute("SortMemberPath")?.Value == property);
                Assert.Equal($"{{Binding {property}Text}}", column.Attribute("Binding")?.Value);
            }
        }
    }

    [Fact]
    public void MainWindow_TrackingCheckboxStaysNextToStopAndLeavesReportLinksAvailable()
    {
        var view = LoadView("MainWindow.xaml");
        XNamespace w = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var stop = Assert.Single(view.Descendants(w + "Button"), e => (string?)e.Attribute("Content") == "Parar preços");
        var box = Assert.Single(view.Descendants(w + "CheckBox"), e => (string?)e.Attribute("Content") == "Acompanhamento");
        Assert.Equal("{Binding StopItemSearchCommand}", (string?)stop.Attribute("Command"));
        Assert.Equal("Horizontal", (string?)stop.Parent!.Attribute("Orientation"));
        Assert.Equal(new[] { stop, box.Parent! }, stop.Parent.Elements());
        Assert.Equal("{Binding IsTrackingQuotation, Mode=OneWay}", (string?)box.Attribute("IsChecked"));
        Assert.Equal("{Binding CanTrackQuotation}", (string?)box.Attribute("IsEnabled"));
        Assert.Single(view.Descendants(), e => (string?)e.Attribute("Click") == "ToggleSearchTracking_Click");
        Assert.Contains(view.Descendants(w + "MenuItem"), e => (string?)e.Attribute("Click") == "SearchPeriods_Click");
        Assert.Contains(view.Descendants(w + "MenuItem"), e => (string?)e.Attribute("Click") == "ItemReport_Click");
    }

    [Fact]
    public void MainWindow_QuotationActions_AreGroupedInCompactMenus()
    {
        var document = LoadView("MainWindow.xaml");
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var buttons = document.Descendants(presentation + "Button").ToArray();
        var groups = new[]
        {
            new
            {
                Header = "Cotações ▾",
                Separators = 2,
                Commands = new[]
                {
                    "{Binding NewQuotationCommand}",
                    "{Binding RenameQuotationCommand}",
                    "{Binding DeleteQuotationCommand}",
                    "{Binding ToggleQuotationMedicationCommand}",
                    "{Binding ManageQuotationGroupsCommand}",
                    "{Binding OrganizeQuotationItemsCommand}",
                    "{Binding RemoveDuplicateQuotationPricesCommand}",
                    "{Binding NewQuotationItemCommand}",
                    "{Binding DeleteQuotationLineCommand}",
                    "{Binding RenameQuotationLineCommand}",
                    "{Binding OpenQuotationItemCommand}",
                    "{Binding ImportQuotationCommand}"
                }
            },
            new
            {
                Header = "Automação ▾",
                Separators = 3,
                Commands = new[]
                {
                    "{Binding AiQuotationCommand}",
                    "{Binding RefineQuotationPromptsCommand}",
                    "{Binding ResumeQuotationAutomationCommand}",
                    "{Binding CancelQuotationAutomationCommand}",
                    "{Binding OpenRestrictiveQuotationSearchCommand}",
                    "{Binding OpenIntermediateQuotationSearchCommand}",
                    "{Binding OpenBroadQuotationSearchCommand}",
                    "{Binding UpdateQuotationSampleCommand}",
                    "{Binding AdjustQuotationWeightsCommand}"
                }
            },
            new
            {
                Header = "Exportar/Importar ▾",
                Separators = 1,
                Commands = new[]
                {
                    "{Binding ExportQuotationCommand}",
                    "{Binding ExportQuotationWithoutEvidenceCommand}",
                    "{Binding ExportQuotationWordCommand}",
                    "{Binding ExportQuotationPriceWordCommand}",
                    "{Binding ExportQuotationPackageCommand}",
                    "{Binding ImportQuotationPackageCommand}"
                }
            }
        };

        foreach (var group in groups)
        {
            var button = Assert.Single(
                buttons,
                element => element.Attribute("Content")?.Value == group.Header);
            Assert.Equal("DropdownMenu_Click", button.Attribute("Click")?.Value);

            var menu = Assert.Single(button.Descendants(presentation + "ContextMenu"));
            var dataContext = Assert.IsType<XAttribute>(menu.Attribute("DataContext")).Value;
            Assert.Contains(
                "PlacementTarget.DataContext",
                dataContext);
            Assert.Equal(group.Separators, menu.Descendants(presentation + "Separator").Count());
            Assert.Equal(
                group.Commands,
                menu.Descendants(presentation + "MenuItem")
                    .Select(element => Assert.IsType<XAttribute>(element.Attribute("Command")).Value)
                    .ToArray());
        }

        var chooseColumns = Assert.Single(
            buttons,
            element => element.Attribute("Content")?.Value == "Escolher colunas — itens");
        Assert.Equal("ChooseColumns_Click", chooseColumns.Attribute("Click")?.Value);
        var chooserTag = Assert.IsType<XAttribute>(chooseColumns.Attribute("Tag")).Value;
        Assert.Contains("QuotationLinesGrid", chooserTag);
    }

    [Fact]
    public void NewQuotationItemWindow_KeepsDescriptionAndMakesQuantityAndUnitOptional()
    {
        var document = LoadView("NewQuotationItemWindow.xaml");
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var textBoxes = document.Descendants(presentation + "TextBox").ToArray();

        Assert.Equal(
            ["DescriptionTextBox", "QuantityTextBox", "UnitTextBox"],
            textBoxes.Select(element => Assert.IsType<XAttribute>(element.Attribute(x + "Name")).Value).ToArray());
        Assert.All(textBoxes, element => Assert.Null(element.Attribute("Text")));
        var labels = document.Descendants(presentation + "TextBlock")
            .Select(element => element.Attribute("Text")?.Value ?? string.Empty)
            .ToArray();
        Assert.Contains("Quantidade (opcional)", labels);
        Assert.Contains("Unidade (opcional)", labels);
        Assert.Contains(document.Descendants(presentation + "Button"), element =>
            element.Attribute("Content")?.Value == "Criar item" &&
            element.Attribute("IsDefault")?.Value == "True");
    }

    [Fact]
    public void QuotationItemWindow_ExposesRequestedDetailsEditorAndPromptSlots()
    {
        var document = LoadView("QuotationItemWindow.xaml");
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var buttons = document.Descendants(presentation + "Button").ToArray();

        var editor = Assert.Single(buttons, element =>
            element.Attribute("Click")?.Value == "EditItemDetails_Click");
        Assert.Contains(
            "CanEditRequestedDetails",
            editor.Attribute("IsEnabled")?.Value ?? string.Empty);
        Assert.Contains(buttons, element => element.Attribute("Click")?.Value == "RestrictivePrompt_Click");
        Assert.Contains(buttons, element => element.Attribute("Click")?.Value == "IntermediatePrompt_Click");
        Assert.Contains(buttons, element => element.Attribute("Click")?.Value == "BroadPrompt_Click");
    }

    [Fact]
    public void ColumnChooser_AppliesOrCancelsDraftInsteadOfChangingLiveGrid()
    {
        var document = LoadView("ColumnChooserWindow.xaml");
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var buttons = document.Descendants(presentation + "Button").ToArray();

        Assert.Contains(buttons, element =>
            element.Attribute("Content")?.Value == "Aplicar" &&
            element.Attribute("Click")?.Value == "Apply_Click");
        Assert.Contains(buttons, element =>
            element.Attribute("Content")?.Value == "Cancelar" &&
            element.Attribute("Click")?.Value == "Cancel_Click");
        Assert.Contains(buttons, element =>
            element.Attribute("Content")?.Value == "Restaurar padrão" &&
            element.Attribute("Click")?.Value == "Reset_Click");
    }

    [Fact]
    public void PriceSortingIsLocalAndRequestedSortBelongsToContractsPanel()
    {
        var document = LoadView("MainWindow.xaml");
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var selector = Assert.Single(document.Descendants(presentation + "ComboBox"), element =>
            element.Attribute("SelectedItem")?.Value == "{Binding SelectedSortOption}");
        Assert.Contains(selector.Ancestors(presentation + "Border"), border =>
            border.Attribute("Visibility")?.Value.Contains("IsContractsPanelOpen", StringComparison.Ordinal) == true);
        var grid = Assert.Single(document.Descendants(presentation + "DataGrid"), element =>
            element.Attribute(x + "Name")?.Value == "ItemResultsGrid");
        Assert.Null(grid.Attribute("Sorting"));
        Assert.Equal("True", grid.Attribute("EnableRowVirtualization")?.Value);
        Assert.Contains(document.Descendants(presentation + "TextBlock"), element =>
            element.Attribute("Text")?.Value == "Clique nas colunas para ordenar os resultados carregados.");
    }

    private static XDocument LoadView(string fileName) =>
        XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Views", fileName));
}
