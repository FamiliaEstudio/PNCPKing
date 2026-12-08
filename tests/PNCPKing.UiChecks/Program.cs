extern alias AppUnderTest;

using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Threading;
using PNCPKing.App.Services;
using PNCPKing.App.ViewModels;
using PNCPKing.Core.Models;
using PNCPKing.Core.Search;
using PNCPKing.Infrastructure.Data;
using PNCPKing.Infrastructure.Services;

internal static partial class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--usability"])
        {
            var usabilityApp = CreateUiApplication();
            usabilityApp.Startup += async (_, _) =>
            {
                try { await CheckUsabilityAsync(); usabilityApp.Shutdown(); }
                catch (Exception error) { Console.Error.WriteLine(error); usabilityApp.Shutdown(1); }
            };
            return usabilityApp.Run();
        }
        if (args is ["--price-improvements"])
        {
            var priceApp = CreateUiApplication();
            priceApp.Startup += async (_, _) =>
            {
                try
                {
                    await CheckPriceHighlightsAsync();
                    await CheckImportedItemEditorAsync();
                    await CheckItemOwnerFocusAsync();
                    priceApp.Shutdown();
                }
                catch (Exception error) { Console.Error.WriteLine(error); priceApp.Shutdown(1); }
            };
            return priceApp.Run();
        }
        if (args is ["--word", var wordOutputDirectory])
        {
            var wordApp = CreateUiApplication();
            wordApp.Startup += async (_, _) =>
            {
                try
                {
                    await CheckQuotationWordAsync(wordOutputDirectory);
                    wordApp.Shutdown();
                }
                catch (Exception error) { Console.Error.WriteLine(error); wordApp.Shutdown(1); }
            };
            return wordApp.Run();
        }
        if (args is ["--appearance" or "--appearance-baseline", var sourceDirectory, var outputDirectory])
        {
            var appearanceApp = CreateUiApplication();
            if (args[0] == "--appearance-baseline") LoadBaselineResources(sourceDirectory);
            appearanceApp.Startup += async (_, _) =>
            {
                try { await CheckAppearanceAsync(sourceDirectory, outputDirectory); appearanceApp.Shutdown(); }
                catch (Exception error) { Console.Error.WriteLine(error); appearanceApp.Shutdown(1); }
            };
            return appearanceApp.Run();
        }
        if (args is ["--main-search"])
        {
            var searchApp = CreateUiApplication();
            searchApp.Startup += async (_, _) =>
            {
                try { await CheckMainSearchAsync(); searchApp.Shutdown(); }
                catch (Exception error) { Console.Error.WriteLine(error); searchApp.Shutdown(1); }
            };
            return searchApp.Run();
        }
        if (args is ["--reading"] or ["--reading-routed"])
        {
            var readingApp = CreateUiApplication();
            readingApp.Startup += async (_, _) =>
            {
                try
                {
                    await CheckReadingAsync(useNativeMouse: args[0] == "--reading");
                    readingApp.Shutdown();
                }
                catch (Exception error) { Console.Error.WriteLine(error); readingApp.Shutdown(1); }
            };
            return readingApp.Run();
        }
        if (args is ["--layout" or "--quotation-baskets"])
        {
            var layoutApp = CreateUiApplication();
            layoutApp.Startup += async (_, _) =>
            {
                try
                {
                    if (args[0] == "--quotation-baskets")
                    {
                        await CheckQuotationNavigationScopeAsync();
                        await CheckBasketPickerPositionAsync();
                        await CheckDuplicatePricesCommandAsync();
                        layoutApp.Shutdown();
                        return;
                    }
                    await CheckMonitorPlacementAsync();
                    Console.WriteLine("Monitor placement: passed");
                    await CheckQuotationGroupsAsync();
                    Console.WriteLine("Quotation groups dialog: passed");
                    CheckQuotationTransfer();
                    Console.WriteLine("Quotation transfer/copy dialog: passed");
                    CheckQuotationPriceTransfer();
                    CheckQuotationPriceContextSelection();
                    Console.WriteLine("Quotation price transfer dialog: passed");
                    await CheckManualBasketLoadingAsync();
                    await CheckSavedManualBasketRefreshAsync();
                    await CheckQuotationNavigationScopeAsync();
                    CheckQuotationOrganization();
                    await CheckManualItemOrderAsync();
                    Console.WriteLine("Quotation organization options: passed");
                    await CheckColumnChooserAsync();
                    Console.WriteLine("Column chooser: passed");
                    CheckGitHubUpdateDialog();
                    Console.WriteLine("GitHub update choices: passed");
                    await CheckBrazilianFormattingAsync();
                    Console.WriteLine("Brazilian currency and quantity formatting: passed");
                    await CheckThemeControlsAsync();
                    Console.WriteLine("Theme controls: passed");
                    CheckCoverageTimeline();
                    Console.WriteLine("Partial publication coverage: passed");
                    layoutApp.Shutdown();
                }
                catch (Exception error) { Console.Error.WriteLine(error); layoutApp.Shutdown(1); }
            };
            return layoutApp.Run();
        }

        if (args.Length < 1) throw new ArgumentException("Informe o JSON de saída e, opcionalmente, uma cópia de benchmark.");
        var app = CreateUiApplication();
        app.Startup += async (_, _) =>
        {
            try
            {
                var samples = new List<UiMeasurement>();
                foreach (var count in new[] { 50, 1000, 10000 })
                    foreach (var sorted in new[] { false, true })
                        samples.Add(await MeasureGridAsync(count, sorted));
                var streaming = args.Length > 1 ? await CheckStreamingAsync(args[1]) : null;
                var githubUpdateDialog = CheckGitHubUpdateDialog();
                var report = new { passed = true, samples, streaming, githubUpdateDialog };
                await File.WriteAllTextAsync(args[0], JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
                Console.WriteLine(JsonSerializer.Serialize(report));
                app.Shutdown();
            }
            catch (Exception error) { Console.Error.WriteLine(error); app.Shutdown(1); }
        };
        return app.Run();
    }

    private static async Task CheckMonitorPlacementAsync()
    {
        var window = new Window
        {
            Title = "Validação de janela em monitor pequeno",
            Width = SystemParameters.PrimaryScreenWidth * 2,
            Height = SystemParameters.PrimaryScreenHeight * 2,
            MinWidth = SystemParameters.PrimaryScreenWidth * 1.5,
            MinHeight = SystemParameters.PrimaryScreenHeight * 1.5
        };
        MonitorAwareWindowBehavior.Attach(window);
        try
        {
            window.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var handle = new WindowInteropHelper(window).Handle;
            var monitor = MonitorFromWindow(handle, 2);
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            Require(monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info), "Monitor não encontrado.");
            Require(GetWindowRect(handle, out var rect), "Janela não encontrada.");
            Require(rect.Left >= info.WorkArea.Left && rect.Top >= info.WorkArea.Top &&
                    rect.Right <= info.WorkArea.Right && rect.Bottom <= info.WorkArea.Bottom,
                "A janela ultrapassou a área útil do monitor.");
        }
        finally { window.Close(); }
    }

    private static void CheckQuotationOrganization()
    {
        var project = new QuotationProject(Guid.NewGuid(), "Projeto de teste", DateTimeOffset.Now, DateTimeOffset.Now)
            { IgnoreItemNumberPrefix = true };
        var window = new AppUnderTest::PNCPKing.App.Views.QuotationOrganizationWindow(project);
        var root = (DockPanel)window.Content;
        var panel = (StackPanel)root.Children.OfType<ScrollViewer>().Single().Content;
        var modes = panel.Children.OfType<RadioButton>().ToArray();
        var options = panel.Children.OfType<CheckBox>().ToArray();
        Require(window.Options.AlphabeticalOnly && window.Options.IgnoreItemNumberPrefix && !window.Options.RemoveItemNumberPrefixes,
            "A organização simples deve estar disponível e preservar a preferência de ignorar prefixos.");
        window.Dispatcher.BeginInvoke(new Action(() =>
        {
            window.Width = 380;
            window.Height = 420;
            window.SizeToContent = SizeToContent.Manual;
            window.UpdateLayout();
            Require(root.ActualWidth > 0 && root.ActualHeight > 0, "A janela de organização não tem conteúdo visível.");
            modes[1].IsChecked = true;
            options[1].IsChecked = true;
            Require(!window.Options.AlphabeticalOnly && window.Options.IgnoreItemNumberPrefix && window.Options.RemoveItemNumberPrefixes,
                "As opções de grupos/cotas e limpeza de todos os itens não foram capturadas.");
            var apply = root.Children.OfType<StackPanel>().Single().Children.OfType<Button>().Single(button => button.IsDefault);
            Require(apply.IsVisible && apply.ActualHeight > 0, "O botão de aplicar não está visível na janela reduzida.");
            apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }));
        Require(window.ShowDialog() == true, "A janela não aplicou as opções escolhidas.");
    }

    private static void CheckQuotationTransfer()
    {
        var project = new QuotationProject(Guid.NewGuid(), "Destino", DateTimeOffset.Now, DateTimeOffset.Now);
        foreach (var copy in new[] { false, true })
        {
            var window = new AppUnderTest::PNCPKing.App.Views.QuotationTransferWindow("Café", [project]);
            var panel = (StackPanel)window.Content;
            var projects = panel.Children.OfType<ComboBox>().Single();
            var buttons = panel.Children.OfType<StackPanel>().Single().Children.OfType<Button>().ToArray();
            var transferButton = buttons.Single(button => (string)button.Content == "Transferir");
            var copyButton = buttons.Single(button => (string)button.Content == "Copiar");
            Require(!transferButton.IsEnabled && !copyButton.IsEnabled,
                "Transferir e copiar devem aguardar a escolha do projeto de destino.");
            window.Dispatcher.BeginInvoke(new Action(() =>
            {
                projects.SelectedItem = project;
                Require(transferButton.IsEnabled && copyButton.IsEnabled,
                    "Escolher o projeto não habilitou transferência e cópia.");
                (copy ? copyButton : transferButton).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }));
            Require(window.ShowDialog() == true && window.Copy == copy && window.Destination == project,
                "A janela não entregou a operação e o destino escolhidos.");
        }
    }

    private static void CheckQuotationPriceTransfer()
    {
        var source = new QuotationBasket { Key = "source", References = [], AveragePrice = 10,
            MinimumPrice = 10, MaximumPrice = 10, MaximumDeviationPercent = 0, Score = 0 };
        var destination = source with { Key = "destination", Kind = QuotationBasketKind.Manual, Name = "Destino" };
        foreach (var cancel in new[] { true, false })
        {
            var window = new AppUnderTest::PNCPKing.App.Views.QuotationPriceTransferWindow(source, [destination], 2);
            var panel = (StackPanel)window.Content;
            var baskets = panel.Children.OfType<ComboBox>().Single();
            var buttons = panel.Children.OfType<StackPanel>().Single().Children.OfType<Button>().ToArray();
            var transfer = buttons.Single(button => button.IsDefault);
            Require(!transfer.IsEnabled && window.Destination is null,
                "Transferir preços deve aguardar a escolha explícita de destino.");
            Require(panel.Children.OfType<TextBlock>().Any(text => text.Text.Contains("cópias manuais")),
                "A transferência deve explicar o tratamento das cestas automáticas.");
            window.Dispatcher.BeginInvoke(new Action(() =>
            {
                window.Width = 360;
                window.UpdateLayout();
                Require(transfer.IsVisible && transfer.ActualHeight > 0, "O botão de transferir não está visível.");
                if (cancel) { window.Close(); return; }
                baskets.SelectedIndex = 0;
                Require(transfer.IsEnabled && window.Destination == destination,
                    "O destino escolhido não foi capturado.");
                transfer.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }));
            Require((window.ShowDialog() == true) == !cancel, "A janela não respeitou confirmação/cancelamento.");
        }
    }

    private static void CheckQuotationPriceContextSelection()
    {
        var windowType = typeof(AppUnderTest::PNCPKing.App.Views.QuotationItemWindow);
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
        var pointerSelection = windowType.GetMethod("SelectRowUnderPointer", flags)!;
        var actionSelection = windowType.GetMethod("SelectPriceForContextMenu", flags)!;
        var items = new[] { "Primeiro preço", "Segundo preço", "Terceiro preço" };
        var grid = new DataGrid
        {
            ItemsSource = items, SelectionMode = DataGridSelectionMode.Extended,
            SelectionUnit = DataGridSelectionUnit.FullRow, AutoGenerateColumns = false,
            IsReadOnly = true, EnableRowVirtualization = false
        };
        grid.Columns.Add(new DataGridTextColumn { Header = "Preço", Binding = new Binding(".") });
        var window = new Window { Content = grid, Width = 500, Height = 300 };
        try
        {
            window.Show();
            window.UpdateLayout();
            foreach (var pointer in new[] { true, false })
            {
                grid.SelectedItems.Clear();
                grid.SelectedItem = items[0];
                grid.SelectedItems.Add(items[1]);
                void Select(int index)
                {
                    if (pointer)
                    {
                        var row = grid.ItemContainerGenerator.ContainerFromItem(items[index]) as DataGridRow;
                        Require(row is not null, "A linha real do DataGrid não foi materializada.");
                        pointerSelection.Invoke(null, [grid, row, true]);
                    }
                    else actionSelection.Invoke(null, [grid, items[index]]);
                }

                Select(1);
                Require(grid.SelectedItems.Count == 2 && grid.SelectedItems.Contains(items[0]) &&
                    grid.SelectedItems.Contains(items[1]),
                    "Clique direito/Ações sobre um preço selecionado perdeu a seleção múltipla.");
                Require(Equals(grid.SelectedItem, items[1]),
                    "As ações individuais devem continuar direcionadas ao preço clicado.");
                Select(2);
                Require(grid.SelectedItems.Count == 1 && Equals(grid.SelectedItem, items[2]),
                    "Clique fora da seleção deve selecionar somente o novo preço.");
            }

            // A grade de pesquisa mantém o comportamento anterior de seleção única no menu.
            grid.SelectedItem = items[0];
            grid.SelectedItems.Add(items[1]);
            var searchRow = grid.ItemContainerGenerator.ContainerFromItem(items[1]) as DataGridRow;
            pointerSelection.Invoke(null, [grid, searchRow, false]);
            Require(grid.SelectedItems.Count == 1 && Equals(grid.SelectedItem, items[1]),
                "O comportamento do menu da pesquisa foi alterado.");
        }
        finally { window.Close(); }
    }

    private static async Task CheckQuotationGroupsAsync()
    {
        var project = new QuotationProject(Guid.NewGuid(), "Grupos", DateTimeOffset.Now, DateTimeOffset.Now);
        int[] quantities = [1, 2, 3, 4, 5, 7, 8, 100];
        decimal[] principal = [1, 2, 3, 3, 4, 6, 6, 75];
        decimal[] reserved = [0, 0, 0, 1, 1, 1, 2, 25];
        string[] numbers = ["11", "12", "13", "1 e 6", "2 e 7", "3 e 8", "4 e 9", "5 e 10"];
        var basket = new QuotationBasket { Key = "chosen", References = [], AveragePrice = 90000.12m,
            MinimumPrice = 90000.12m, MaximumPrice = 90000.12m, MaximumDeviationPercent = 0, Score = 100 };
        var analyses = quantities.Select(quantity => new QuotationLineAnalysis(new QuotationLine
        {
            Id = Guid.NewGuid(), ProjectId = project.Id, Description = $"Item {quantity:D3}",
            RequestedQuantity = quantity, RequestedUnit = "unidade", SelectedBasketKey = "chosen", SelectionConfirmed = true
        }, [], [basket], 0, 0, 0, 0, 0)).ToArray();
        var window = new PNCPKing.App.Views.QuotationGroupsWindow(new(project, analyses)) { Width = 900, Height = 550 };
        MonitorAwareWindowBehavior.Attach(window);
        try
        {
            window.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var root = (DockPanel)window.Content;
            var grid = root.Children.OfType<DataGrid>().Single();
            Require(grid.ActualHeight > 150, "A lista de membros não tem altura utilizável.");
            Require(grid.Items.Count == quantities.Length && grid.Columns.Count == 10, "Colunas da organização ausentes.");
            var rows = grid.Items.Cast<PNCPKing.App.Views.QuotationGroupsWindow.ItemRow>().ToArray();
            var row = rows.Single(value => value.Quantity == 4);
            Require(row.Numbers == "1 e 2" && row.PrincipalQuantity == 3 && row.ReservedQuantity == 1,
                "A prévia das cotas está incorreta.");
            grid.SelectAll();
            var actions = root.Children.OfType<WrapPanel>().Single();
            var create = actions.Children.OfType<Button>().Single(button => (string)button.Content == "Criar com seleção");
            create.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(window.Groups.Count == 1 && row.ResultGroups == "Grupo 1 — Principal / Grupo 2 — Reservada",
                "O agrupamento não gerou grupos principal e reservado distintos.");
            for (var index = 0; index < rows.Length; index++)
            {
                var item = rows[index];
                Require(item.Numbers == numbers[index] && item.PrincipalQuantity == principal[index] &&
                        item.ReservedQuantity == reserved[index], $"A divisão do item de {item.Quantity} unidades está incorreta.");
                Require(item.PrincipalValue == (principal[index] * 90000.12m).ToString("C2") &&
                        item.ReservedValue == (reserved[index] * 90000.12m).ToString("C2"),
                    "Os valores da prévia não correspondem às quantidades de cada cota.");
                if (item.Quantity < 4)
                    Require(item.ResultGroups == "Grupo 3 — Sem cota" &&
                            item.Note == "Reserva zero: quantidade integral em grupo sem cota",
                        "O item de quantidade pequena foi incluído na reservada ou perdeu sua observação.");
            }
            var remove = actions.Children.OfType<Button>().Single(button => (string)button.Content == "Excluir grupo");
            remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(window.Groups.Count == 0 && grid.Items.Count == quantities.Length, "Excluir o grupo removeu itens.");
            grid.UnselectAll();
            foreach (var small in rows.Where(value => value.Quantity < 4)) grid.SelectedItems.Add(small);
            create.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(window.Groups.Count == 1, "Não foi possível criar o grupo de pequenas quantidades.");
            foreach (var small in rows.Where(value => value.Quantity < 4))
                Require(small.ResultGroups == "Grupo 1 — Sem cota" && small.ReservedQuantity == 0 &&
                        small.PrincipalQuantity == small.Quantity && small.Numbers == small.Quantity.ToString(),
                    "O grupo de pequenas quantidades gerou uma reserva ou numeração indevida.");
        }
        finally { window.Close(); }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor, WorkArea;
        public uint Flags;
    }

    private static object CheckGitHubUpdateDialog()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var manifest = new OfficialUpdateManifest(2, 29, today.AddDays(-19), today,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, Guid.NewGuid().ToString("N"), []);
        var priceFile = new ReleaseFile("prices.pncpupdate", 2048, new string('b', 64));
        var prices = new PriceUpdatePackage(manifest, 4096, new(priceFile.Size, priceFile.Sha256, [priceFile]));
        var plan = new GitHubUpdatePlan(
            new AppUpdateManifest(1, "1.2.4", "win-x64", SqliteContractRepository.CurrentSchemaVersion,
                new ReleaseFile("PNCPKing.exe", 1024, new string('a', 64))),
            prices, "Nova versão disponível.", "Preços disponíveis.");
        var notes = new GitHubReleaseNotes(
            [new("1.2.4", string.Join('\n', Enumerable.Repeat("Melhoria de cotação em várias telas.", 100)))], null);
        var window = new PNCPKing.App.Views.GitHubUpdateWindow(plan, notes);
        try
        {
            window.Show();
            window.UpdateLayout();
            var panel = (Grid)window.Content;
            var buttons = panel.Children.OfType<StackPanel>().Single().Children.OfType<Button>().ToArray();
            var notesScroll = panel.Children.OfType<ScrollViewer>()
                .Single(value => Grid.GetRow(value) == 1);
            var update = buttons.Single(b => Equals(b.Content, "Atualizar agora"));
            Require(update.IsEnabled, "A atualização disponível não habilitou o botão.");
            Require(buttons.Any(b => b.IsCancel), "A prévia precisa permitir cancelar.");
            var choices = VisualChildren(window).OfType<CheckBox>().ToArray();
            var programChoice = choices.Single(value => Equals(value.Content, "Atualizar o programa"));
            var pricesChoice = choices.Single(value => Equals(value.Content, "Atualizar os preços"));
            Require(window.UpdateProgram && window.UpdatePrices, "As duas atualizações disponíveis devem vir selecionadas.");
            programChoice.IsChecked = false;
            Require(!window.UpdateProgram && window.UpdatePrices && update.IsEnabled,
                "Não foi possível escolher somente os preços.");
            pricesChoice.IsChecked = false;
            Require(!update.IsEnabled, "Nenhuma escolha deve impedir a atualização.");
            programChoice.IsChecked = true;
            Require(window.UpdateProgram && !window.UpdatePrices && update.IsEnabled,
                "Não foi possível escolher somente o programa.");
            pricesChoice.IsChecked = true;
            Require(window.UpdateProgram && window.UpdatePrices && update.IsEnabled,
                "Não foi possível escolher as duas atualizações.");
            foreach (var (width, height) in new[] { (380d, 280d), (660d, 520d), (900d, 700d) })
            {
                window.Width = width;
                window.Height = height;
                window.UpdateLayout();
                Require(notesScroll.ScrollableHeight > 0, "Notas longas precisam de rolagem própria.");
                foreach (var button in buttons)
                {
                    Require(button.IsVisible, "Botões precisam permanecer visíveis.");
                    var bounds = button.TransformToAncestor(window).TransformBounds(new Rect(button.RenderSize));
                    Require(bounds.Bottom <= window.ActualHeight, "Botão fora da janela de atualização.");
                }
            }
            var dependent = new PNCPKing.App.Views.GitHubUpdateWindow(plan, notes, pricesRequireProgramUpdate: true);
            try
            {
                dependent.Show();
                var dependentChoices = VisualChildren(dependent).OfType<CheckBox>().ToArray();
                var dependentProgram = dependentChoices.Single(value => Equals(value.Content, "Atualizar o programa"));
                var dependentPrices = dependentChoices.Single(value => Equals(value.Content, "Atualizar os preços"));
                dependentProgram.IsChecked = false;
                Require(!dependentPrices.IsEnabled && !dependent.UpdatePrices,
                    "Um pacote incompatível exige atualizar o programa antes dos preços.");
                dependentProgram.IsChecked = true;
                dependentPrices.IsChecked = true;
                Require(dependent.UpdateProgram && dependent.UpdatePrices,
                    "A dependência impediu selecionar programa e preços juntos.");
            }
            finally { dependent.Close(); }
            var priceOnly = new PNCPKing.App.Views.GitHubUpdateWindow(plan with { App = null });
            try
            {
                priceOnly.Show();
                Require(!priceOnly.UpdateProgram && priceOnly.UpdatePrices,
                    "Preços disponíveis precisam funcionar sem uma nova versão do programa.");
            }
            finally { priceOnly.Close(); }
            var driveFile = new DrivePriceFile("drivefile123456", "base-atual.pncpking", 4484945638L, 1794398450761L);
            var drivePlan = plan with { Package = null };
            var driveWindow = new PNCPKing.App.Views.GitHubUpdateWindow(drivePlan, notes, driveFiles: [driveFile]);
            try
            {
                driveWindow.Show();
                Require(driveWindow.UpdatePrices && driveWindow.SelectedDriveFile == driveFile,
                    "Um único arquivo do Drive precisa ser selecionado automaticamente, inclusive acima de 4 GiB.");
                var driveChoices = VisualChildren(driveWindow).OfType<CheckBox>().ToArray();
                driveChoices.Single(value => Equals(value.Content, "Atualizar o programa")).IsChecked = false;
                Require(driveWindow.UpdatePrices && !driveWindow.UpdateProgram, "Preços do Drive devem funcionar sem atualizar o programa.");
                driveChoices.Single(value => Equals(value.Content, "Atualizar os preços")).IsChecked = false;
                Require(!driveWindow.UpdatePrices, "Desmarcar preços não pode manter download do Drive selecionado.");
                Require(VisualChildren(driveWindow).OfType<Button>().Any(b => b.IsCancel), "O Drive precisa permitir cancelar a prévia.");
            }
            finally { driveWindow.Close(); }
            var multipleDrive = new PNCPKing.App.Views.GitHubUpdateWindow(drivePlan,
                driveFiles: [driveFile, driveFile with { Id = "secondfile12345", Name = "segunda-base.pncpking" }]);
            try
            {
                multipleDrive.Show();
                Require(!multipleDrive.UpdatePrices && multipleDrive.SelectedDriveFile is null,
                    "Vários arquivos do Drive exigem escolha explícita.");
                var multipleUpdate = VisualChildren(multipleDrive).OfType<Button>().Single(b => Equals(b.Content, "Atualizar agora"));
                Require(!multipleUpdate.IsEnabled, "Preços marcados sem pacote não podem virar atualização somente do programa.");
                var multiplePrices = VisualChildren(multipleDrive).OfType<CheckBox>().Single(b => Equals(b.Content, "Atualizar os preços"));
                multiplePrices.IsChecked = false;
                Require(multipleUpdate.IsEnabled, "Desmarcar preços deve permitir atualizar somente o programa.");
                multiplePrices.IsChecked = true;
                var picker = VisualChildren(multipleDrive).OfType<ComboBox>().Single();
                picker.SelectedIndex = 1;
                Require(multipleDrive.UpdatePrices && multipleDrive.SelectedDriveFile?.Id == "secondfile12345",
                    "A escolha precisa usar exatamente o arquivo selecionado.");
                picker.SelectedIndex = -1;
                Require(!multipleDrive.UpdatePrices, "Limpar a seleção deve impedir download sem pacote.");
            }
            finally { multipleDrive.Close(); }
            var unavailableDrive = new PNCPKing.App.Views.GitHubUpdateWindow(drivePlan, driveFiles: []);
            try
            {
                unavailableDrive.Show();
                Require(unavailableDrive.UpdateProgram && !unavailableDrive.UpdatePrices,
                    "Drive indisponível não pode bloquear a atualização somente do programa.");
            }
            finally { unavailableDrive.Close(); }
            return new { passed = true, programOnly = true, pricesOnly = true, both = true,
                compatibilityRequired = true, cancelAvailable = true, driveSelection = true, window.ActualHeight };
        }
        finally { window.Close(); }
    }

    private static async Task<UiMeasurement> MeasureGridAsync(int initialCount, bool sorted)
    {
        var initial = Enumerable.Range(0, initialCount).Select(LongRow).ToArray();
        initial[0].IsPinned = true;
        initial[1].IsSelectedForBasket = true;
        var rows = new RangeObservableCollection<ItemSearchDisplayRow>();
        var grid = CreateGrid(rows);
        var window = new Window { Title = "Validação da tabela PNCP King", Width = 1100, Height = 430, Content = new PNCPKing.App.Controls.GridReader { Table = grid } };
        var view = CollectionViewSource.GetDefaultView(rows);
        var batchTimes = new List<double>();
        var inputDelays = new List<double>();
        var pageTimes = new List<double>();
        using var buffer = new UiBatchBuffer<ItemSearchDisplayRow>(batch =>
        {
            var start = Stopwatch.GetTimestamp();
            foreach (var row in batch) rows.Add(row);
            batchTimes.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        });
        window.Show();
        rows.AddRange(initial);
        if (sorted) view.SortDescriptions.Add(new SortDescription(nameof(ItemSearchDisplayRow.PublicationDate), ListSortDirection.Descending));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        // Warm the renderer/JIT before collecting input latency and batch application time.
        buffer.Enqueue(Enumerable.Range(initialCount, 50).Select(LongRow));
        await buffer.FlushAsync();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        batchTimes.Clear();
        for (var round = 0; round < 30; round++)
        {
            rows.ReplaceAll(initial);
            grid.SelectedItem = initial[1];
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var added = Enumerable.Range(initialCount + round * 50, 50).Select(LongRow).ToArray();
            var queued = Stopwatch.GetTimestamp();
            var input = grid.Dispatcher.BeginInvoke(DispatcherPriority.Input,
                new Action(() => inputDelays.Add(Stopwatch.GetElapsedTime(queued).TotalMilliseconds)));
            var start = Stopwatch.GetTimestamp();
            buffer.Enqueue(added);
            await buffer.FlushAsync();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await input;
            pageTimes.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            Require(rows.Count == initialCount + 50, "A página perdeu linhas.");
            Require(ReferenceEquals(grid.SelectedItem, initial[1]) && initial[0].IsPinned && initial[1].IsSelectedForBasket,
                "A inserção alterou seleção/fixação/cesta.");
            var actual = view.Cast<ItemSearchDisplayRow>().ToArray();
            var expected = sorted ? rows.OrderByDescending(row => row.PublicationDate).ToArray() : rows.ToArray();
            Require(sorted ? actual.Select(row => row.PublicationDate).SequenceEqual(expected.Select(row => row.PublicationDate))
                : actual.SequenceEqual(expected), "A visualização não manteve a ordenação escolhida.");
        }
        window.Close();
        var p95 = Percentile95(inputDelays);
        Require(p95 < 100, $"Dispatcher p95 = {p95:F2} ms para {initialCount} linhas, sorted={sorted}.");
        return new(initialCount, sorted, inputDelays.Count, p95, inputDelays.Max(),
            Percentile95(batchTimes), Percentile95(pageTimes));
    }

    private static async Task<object> CheckStreamingAsync(string path)
    {
        Require(Path.GetDirectoryName(Path.GetFullPath(path))!.Contains("benchmark", StringComparison.OrdinalIgnoreCase),
            "A verificação exige uma cópia de benchmark.");
        var before = new FileInfo(path);
        var length = before.Length;
        var modified = before.LastWriteTimeUtc;
        var repository = new SqlitePriceCacheRepository(new SqliteConnectionFactory(path, resourceProbe: new Probe(), readOnly: true));
        var today = DateOnly.FromDateTime(DateTime.Today);
        var query = new SearchQuery("Café -máquina -cápsula -cafeteira \"pacote \"unidade", GeoScope.All,
            DataWindow.Start(today), today);
        var expression = SearchText.Parse(query.Text);
        var rows = new RangeObservableCollection<ItemSearchDisplayRow>();
        var grid = CreateGrid(rows);
        var window = new Window { Title = "Validação da entrega progressiva", Width = 1100, Height = 430, Content = grid };
        var view = CollectionViewSource.GetDefaultView(rows);
        using var firstApplied = new ManualResetEventSlim();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        Task<PriceCacheLocalPage>? pending = null;
        var beforeCompletion = false;
        using var buffer = new UiBatchBuffer<ItemSearchDisplayRow>(batch =>
        {
            foreach (var row in batch) rows.Add(row);
            if (!firstApplied.IsSet)
            {
                beforeCompletion = pending is { IsCompleted: false };
                firstApplied.Set();
            }
        });
        window.Show();
        IProgress<PriceCacheLocalProgress> ui = new Progress<PriceCacheLocalProgress>(value =>
            buffer.Enqueue(value.Rows.Select(row => new ItemSearchDisplayRow(row))));
        var paused = false;
        var progress = new InlineProgress(value =>
        {
            ui.Report(value);
            if (!paused && value.Rows.Count > 0)
            {
                paused = true;
                Require(firstApplied.Wait(TimeSpan.FromSeconds(5), timeout.Token), "A tabela esperou o término da página.");
            }
        });
        try
        {
            pending = Task.Run(() => repository.SearchLocalAfterAsync(query, expression, null, null, null, 50,
                PriceCacheLocalReadOrder.Discovery, progress, timeout.Token));
            var first = await pending;
            await buffer.FlushAsync();
            Require(beforeCompletion && rows.Count == 50, "A primeira página não foi entregue progressivamente.");
            Require(rows.Select(row => Key(row.Source)).SequenceEqual(first.Rows!.Select(Key)), "A grade não corresponde à primeira página.");
            var cursor = first.Cursor;
            view.SortDescriptions.Add(new SortDescription(nameof(ItemSearchDisplayRow.PublicationDate), ListSortDirection.Descending));
            Require(first.Cursor == cursor, "Ordenar alterou o cursor.");
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            var second = await Task.Run(() => repository.SearchLocalAfterAsync(query, expression, null, null, cursor, 50,
                PriceCacheLocalReadOrder.Discovery, ui, timeout.Token));
            await buffer.FlushAsync();
            Require(rows.Count == 100 && rows.Select(row => Key(row.Source)).Distinct().Count() == 100, "A continuação perdeu ou repetiu preços.");
            Require(rows.Select(row => Key(row.Source)).SequenceEqual(first.Rows!.Concat(second.Rows!).Select(Key)),
                "A ordenação visual alterou a ordem de descoberta.");
            Require(view.Cast<ItemSearchDisplayRow>().Select(row => row.PublicationDate)
                .SequenceEqual(rows.OrderByDescending(row => row.PublicationDate).Select(row => row.PublicationDate)),
                "A segunda página não respeitou a ordenação visual.");
            return new { rows = rows.Count, appliedBeforeCompletion = beforeCompletion, sortedContinuation = true,
                note = "Produtor pausado deliberadamente após a primeira entrega; não é benchmark de velocidade." };
        }
        finally
        {
            window.Close();
            var after = new FileInfo(path);
            Require(after.Length == length && after.LastWriteTimeUtc == modified, "A cópia de benchmark foi alterada.");
        }
    }

    private static DataGrid CreateGrid(object rows)
    {
        var grid = new DataGrid { ItemsSource = (System.Collections.IEnumerable)rows, AutoGenerateColumns = false,
            IsReadOnly = true, EnableRowVirtualization = true, EnableColumnVirtualization = true };
        VirtualizingPanel.SetVirtualizationMode(grid, VirtualizationMode.Recycling);
        foreach (var field in new[] { "PublicationDate", "Uf", "Description", "Unit", "HomologatedQuantity", "Supplier", "HomologatedUnitValue" })
            grid.Columns.Add(new DataGridTextColumn { Header = field, Binding = new Binding(field), Width = 145 });
        return grid;
    }

    private static ItemSearchDisplayRow DisplayRow(int index)
    {
        var contract = new ContractRecord { PncpId = $"check-{index}", Cnpj = "12345678000190", PurchaseYear = 2026,
            PurchaseSequence = index + 1, Object = "Café", Uf = "SP", Municipality = "Ribeirão Preto",
            PublicationDate = new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero).AddDays(-(index * 71 % 333)) };
        var item = new ProcurementItem { ContractId = contract.PncpId, ItemNumber = 1, Description = "Café torrado", Unit = "KG" };
        var price = new HomologationResult { ContractId = contract.PncpId, ItemNumber = 1, ResultSequence = 1,
            SupplierName = "Fornecedor", ResultStatusId = 1, HomologatedUnitValueScaled = DecimalScale.ToScaled(25m) };
        return new(new ItemSearchRow(contract, item, price, ItemSearchPriceState.Homologated, "Preço local", false));
    }

    private static string Key(ItemSearchRow row) => $"{row.Contract.PncpId}|{row.Item.ItemNumber}|{row.Result!.ResultSequence}";
    private static double Percentile95(List<double> values) => values.Order().ElementAt((int)Math.Ceiling(values.Count * 0.95) - 1);
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private sealed record UiMeasurement(int InitialRows, bool Sorted, int Samples, double DispatcherP95Ms,
        double DispatcherMaxMs, double BatchApplyP95Ms, double PageApplyP95Ms);
    private sealed class Probe : ISystemResourceProbe
    { public SystemResourceSnapshot GetSnapshot() => SystemResourceProbe.CreateSnapshot(6L << 30, 2L << 30, 65, 4); }
    private sealed class InlineProgress(Action<PriceCacheLocalProgress> report) : IProgress<PriceCacheLocalProgress>
    { public void Report(PriceCacheLocalProgress value) => report(value); }
}
