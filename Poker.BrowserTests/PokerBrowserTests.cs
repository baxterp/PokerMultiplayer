using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Microsoft.Playwright;
using NUnit.Framework;
using static Microsoft.Playwright.Assertions;

namespace Poker.BrowserTests;

[TestFixture]
[NonParallelizable]
public sealed class PokerBrowserTests
{
    private readonly List<IBrowserContext> _contexts = [];
    private Process? _server;
    private IPlaywright? _playwright;
    private IBrowser? _browser;
    private string _projectRoot = string.Empty;
    private string _baseUrl = string.Empty;

    [OneTimeSetUp]
    public async Task StartApplicationAndBrowser()
    {
        _projectRoot = FindProjectRoot();
        var gameDirectory = Path.Combine(_projectRoot, "App_Data", "Games");
        if (Directory.Exists(gameDirectory))
        {
            Directory.Delete(gameDirectory, true);
        }

        Directory.CreateDirectory(gameDirectory);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        _baseUrl = $"http://127.0.0.1:{port}";
        await StartServerAsync();
        _playwright = await Playwright.CreateAsync();
        _browser = await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
    }

    [OneTimeTearDown]
    public async Task StopApplicationAndBrowser()
    {
        foreach (var context in _contexts)
        {
            await context.CloseAsync();
        }

        if (_browser is not null)
        {
            await _browser.CloseAsync();
        }

        _playwright?.Dispose();
        await StopServerAsync();
    }

    [Test]
    public async Task LobbyValidatesNamesCodesAndSixPlayerLimit()
    {
        var host = await NewPageAsync();
        await host.Locator("#createRoom").ClickAsync();
        await Expect(host.Locator("#errorMessage")).ToContainTextAsync("Enter a name");

        await host.Locator("#playerName").FillAsync("Alice");
        await host.Locator("#createRoom").ClickAsync();
        await host.Locator("#game").WaitForAsync();
        var code = await host.Locator("#roomCode").InnerTextAsync();
        Assert.That(code, Does.Match("^\\d{4}$"));

        await host.Context.GrantPermissionsAsync(new[] { "clipboard-read", "clipboard-write" });
        await host.Locator("#copyCode").ClickAsync();
        Assert.That(await host.EvaluateAsync<string>("() => navigator.clipboard.readText()"), Is.EqualTo(code));

        var guest = await NewPageAsync();
        await guest.Locator("#playerName").FillAsync("Bob");
        await guest.Locator("#joinCode").FillAsync("0000");
        await guest.Locator("#joinRoom").ClickAsync();
        await Expect(guest.Locator("#errorMessage")).ToContainTextAsync("does not exist");
        await guest.Locator("#joinCode").FillAsync(code);
        await guest.Locator("#joinRoom").ClickAsync();
        await guest.Locator("#game").WaitForAsync();

        var duplicate = await NewPageAsync();
        await duplicate.Locator("#playerName").FillAsync("Alice");
        await duplicate.Locator("#joinCode").FillAsync(code);
        await duplicate.Locator("#joinRoom").ClickAsync();
        await Expect(duplicate.Locator("#errorMessage")).ToContainTextAsync("already being used");

        var carol = await NewPageAsync();
        await JoinAsync(carol, code, "Carol");
        var dave = await NewPageAsync();
        await JoinAsync(dave, code, "Dave");
        var fifth = await NewPageAsync();
        await JoinAsync(fifth, code, "Eve");
        var sixth = await NewPageAsync();
        await JoinAsync(sixth, code, "Frank");
        var seventh = await NewPageAsync();
        await seventh.Locator("#playerName").FillAsync("Grace");
        await seventh.Locator("#joinCode").FillAsync(code);
        await seventh.Locator("#joinRoom").ClickAsync();
        await Expect(seventh.Locator("#errorMessage")).ToContainTextAsync("already has six players");
        await Expect(host.Locator("#players .player-seat")).ToHaveCountAsync(6);
        Assert.That(await host.Locator("#startHand").IsDisabledAsync(), Is.False);
    }

    [Test]
    public async Task PlayersCanBetRaiseCallCheckAndReachShowdownWithPrivateCards()
    {
        var (host, code) = await CreatePlayerAsync("Alice");
        var guest = await NewPageAsync();
        var pageErrors = new List<string>();
        host.PageError += (_, error) => pageErrors.Add(error);
        guest.PageError += (_, error) => pageErrors.Add(error);
        await JoinAsync(guest, code, "Bob");
        await Expect(host.Locator("#equityMeter")).ToBeHiddenAsync();
        await host.Locator("#startHand").ClickAsync();

        await Expect(host.Locator("#potLabel")).ToHaveTextAsync("Pot £100,000");
        await Expect(host.Locator("#equityMeter")).ToBeVisibleAsync();
        await Expect(guest.Locator("#equityMeter")).ToBeVisibleAsync();
        Assert.That(await host.Locator("#equityValue").InnerTextAsync(), Does.Match("^\\d{1,3}%$"));
        Assert.That(await host.Locator("#equityProgress").EvaluateAsync<double>("element => Number(element.value)"), Is.InRange(0, 100));
        await Expect(host.Locator("#privateCards .playing-card")).ToHaveCountAsync(2);
        await Expect(host.Locator("#privateBestHand")).ToBeVisibleAsync();
        Assert.That(await host.Locator("#privateBestHand").InnerTextAsync(), Does.StartWith("Current best hand: "));
        await Expect(host.Locator("#players .player-seat").First.Locator(".best-hand-label")).ToBeVisibleAsync();
        await Expect(host.Locator("#players .player-seat").Nth(1).Locator(".playing-card")).ToHaveCountAsync(0);
        await Expect(host.Locator("#players .player-seat").Nth(1).Locator(".best-hand-label")).ToHaveCountAsync(0);
        await Expect(guest.Locator("#actionControls")).ToBeVisibleAsync();
        await Expect(guest.Locator("#checkAction")).ToBeEnabledAsync();
        await Expect(guest.Locator("#callAction")).ToBeDisabledAsync();
        await guest.Locator("#betAmount").FillAsync("5000");
        await guest.Locator("#betAction").ClickAsync();
        await Expect(guest.Locator("#errorMessage")).ToContainTextAsync("at least £10,000");
        await Expect(guest.Locator("#potLabel")).ToHaveTextAsync("Pot £100,000");

        await guest.Locator("#betAmount").FillAsync("10000");
        await guest.Locator("#betAction").ClickAsync();
        await Expect(host.Locator("#chipEffects .chip-to-pot").Filter(new() { HasText = "£10K" }).First).ToBeVisibleAsync();
        await Expect(host.Locator("#actionControls")).ToBeVisibleAsync();
        await Expect(host.Locator("#checkAction")).ToBeDisabledAsync();
        await Expect(host.Locator("#callAction")).ToBeEnabledAsync();
        await host.Locator("#betAmount").FillAsync("20000");
        await host.Locator("#betAction").ClickAsync();
        await Expect(guest.Locator("#chipEffects .chip-to-pot").Filter(new() { HasText = "£20K" }).First).ToBeVisibleAsync();
        await Expect(guest.Locator("#actionControls")).ToBeVisibleAsync();
        await guest.Locator("#callAction").ClickAsync();
        await Expect(host.Locator("#chipEffects .chip-to-pot").Filter(new() { HasText = "£10K" }).First).ToBeVisibleAsync();

        await CheckStreetAsync(guest, host);
        await Expect(host.Locator("#notifications")).ToContainTextAsync("The turn card is on the table.");
        await CheckStreetAsync(guest, host);
        await Expect(host.Locator("#notifications")).ToContainTextAsync("The river card is on the table.");
        await CheckStreetAsync(guest, host);
        await Expect(host.Locator("#notifications")).ToContainTextAsync("Showdown complete. Payouts have been awarded.");
        await Expect(host.Locator("#communityCards .playing-card")).ToHaveCountAsync(5);
        await Expect(host.Locator("#phaseLabel")).ToHaveTextAsync("Hand complete");
        await Expect(host.Locator("#players .player-seat").Nth(1).Locator(".best-hand-label")).ToBeVisibleAsync();
        await Expect(host.Locator("#winnerModal")).ToBeVisibleAsync();
        await Expect(guest.Locator("#winnerModal")).ToBeVisibleAsync();
        await Expect(host.Locator("#winnerTitle")).ToHaveTextAsync("Hand complete");
        await Expect(guest.Locator("#winnerMessage")).ToContainTextAsync("wins the hand!");
        await Expect(host.Locator("#chipEffects .chip-win, #chipEffects .chip-loss")).ToHaveCountAsync(2);
        await Expect(guest.Locator("#chipEffects .chip-win, #chipEffects .chip-loss")).ToHaveCountAsync(2);
        Assert.That(await host.Locator("#chipEffects .chip-win").CountAsync() +
                    await host.Locator("#chipEffects .chip-loss").CountAsync(), Is.EqualTo(2));
        Assert.That(pageErrors, Is.Empty);
        await Expect(host.Locator("#players .player-seat").Nth(1).Locator(".playing-card")).ToHaveCountAsync(2);
        await host.Locator("#closeWinnerModal").ClickAsync();
        await guest.Locator("#closeWinnerModal").ClickAsync();

        var totalChips = await host.Locator("#players .player-seat").EvaluateAllAsync<int>(
            "seats => seats.reduce((total, seat) => total + Number(seat.querySelectorAll('span')[0].textContent.replace(/[^0-9]/g, '')), 0)");
        Assert.That(totalChips, Is.EqualTo(2_000_000));

        await host.Locator("#startHand").ClickAsync();
        await Expect(host.Locator("#handNumber")).ToHaveTextAsync("Hand 2");
    }

    [Test]
    public async Task AllInPreFlopBetAwardsMainAndSidePots()
    {
        var (host, code) = await CreatePlayerAsync("Alice");
        var guest = await NewPageAsync();
        var pageErrors = new List<string>();
        host.PageError += (_, error) => pageErrors.Add(error);
        guest.PageError += (_, error) => pageErrors.Add(error);
        await JoinAsync(guest, code, "Bob");

        await host.Locator("#startHand").ClickAsync();
        Assert.That(await host.Locator("#privateCards .playing-card").First.EvaluateAsync<string>(
            "element => getComputedStyle(element).animationName"), Does.Contain("card-deal"));
        var firstToAct = await host.Locator("#actionControls").IsVisibleAsync() ? host : guest;
        var secondToAct = firstToAct == host ? guest : host;
        await firstToAct.Locator("#betAmount").FillAsync("950000");
        await firstToAct.Locator("#betAction").ClickAsync();
        await Expect(host.Locator("#chipEffects .flying-chip")).ToHaveCountAsync(1);
        await Expect(guest.Locator("#chipEffects .flying-chip")).ToHaveCountAsync(1);
        Assert.That(await host.Locator("#chipEffects .flying-chip").EvaluateAsync<string>(
            "element => getComputedStyle(element).animationName"), Does.Contain("chip-to-pot"));
        await secondToAct.Locator("#callAction").ClickAsync();

        await Expect(host.Locator("#winnerModal")).ToBeVisibleAsync();
        await Expect(guest.Locator("#winnerModal")).ToBeVisibleAsync();
        Assert.That(await host.Locator("#winnerModal").EvaluateAsync<bool>("dialog => dialog.open"), Is.True);
        Assert.That(await guest.Locator("#winnerModal").EvaluateAsync<bool>("dialog => dialog.open"), Is.True);
        await Expect(host.Locator("#winnerTitle")).ToHaveTextAsync("Hand complete");
        await Expect(guest.Locator("#winnerTitle")).ToHaveTextAsync("Hand complete");
        var winnerMessage = await host.Locator("#winnerMessage").InnerTextAsync();
        Assert.That(winnerMessage, Does.Match("^(Alice wins the hand!|Bob wins the hand!|Alice and Bob win the hand!)$"));
        await Expect(guest.Locator("#winnerMessage")).ToHaveTextAsync(winnerMessage);
        await Expect(host.Locator("#phaseLabel")).ToHaveTextAsync("Hand complete");
        await Expect(guest.Locator("#phaseLabel")).ToHaveTextAsync("Hand complete");
        Assert.That(pageErrors, Is.Empty);
        Assert.That(await host.Locator("#winnerModal").EvaluateAsync<bool>("dialog => dialog.open"), Is.True);
        Assert.That(await guest.Locator("#winnerModal").EvaluateAsync<bool>("dialog => dialog.open"), Is.True);
        await host.Locator("#closeWinnerModal").ClickAsync();
        await Expect(host.Locator("#winnerModal")).Not.ToBeVisibleAsync();
    }

    [Test]
    public async Task DarkThemeLargeControlsCardsAndEventToastsAreVisible()
    {
        var host = await NewPageAsync();
        Assert.That(await host.Locator("#createRoom").EvaluateAsync<double>("element => element.getBoundingClientRect().height"), Is.GreaterThanOrEqualTo(60));
        await host.Locator("#playerName").FillAsync("Alice");
        await host.Locator("#createRoom").ClickAsync();
        await host.Locator("#game").WaitForAsync();
        var code = await host.Locator("#roomCode").InnerTextAsync();
        Assert.That(await host.EvaluateAsync<string>("() => getComputedStyle(document.body).backgroundColor"), Is.EqualTo("rgb(9, 14, 14)"));
        Assert.That(await host.Locator(".site-nav").EvaluateAsync<string>("element => getComputedStyle(element).backgroundColor"), Is.EqualTo("rgb(17, 26, 26)"));
        Assert.That(await host.Locator(".site-footer").EvaluateAsync<string>("element => getComputedStyle(element).backgroundColor"), Is.EqualTo("rgb(17, 26, 26)"));
        await Expect(host.Locator("#dealerCallout")).ToHaveCountAsync(0);
        Assert.That(await host.Locator("#copyCode").EvaluateAsync<double>("element => element.getBoundingClientRect().height"), Is.GreaterThanOrEqualTo(48));
        await Expect(host.Locator("#notifications")).ToContainTextAsync($"Room {code} created");

        var guest = await NewPageAsync();
        await JoinAsync(guest, code, "Bob");
        await Expect(host.Locator("#notifications")).ToContainTextAsync("Bob joined the game");
        await host.Locator("#startHand").ClickAsync();
        await Expect(host.Locator("#notifications")).ToContainTextAsync("Hand 1 started");
        await Expect(host.Locator("#privateCards .playing-card")).ToHaveCountAsync(2);
        Assert.That(await host.Locator("#privateCards .playing-card").First.EvaluateAsync<double>("element => parseFloat(getComputedStyle(element).height)"), Is.GreaterThanOrEqualTo(100));
        await Expect(host.Locator("#privateCards .card-rank")).ToHaveCountAsync(4);
        await Expect(host.Locator("#privateCards .card-emblem")).ToHaveCountAsync(2);
        var firstCard = host.Locator("#privateCards .playing-card").First;
        var expectedCardColor = await firstCard.EvaluateAsync<string>(
            "element => element.classList.contains('red-card') ? 'rgb(255, 149, 140)' : 'rgb(255, 227, 160)'");
        Assert.That(await host.Locator("#privateCards .card-rank").First.EvaluateAsync<string>(
            "element => getComputedStyle(element).color"), Is.EqualTo(expectedCardColor));
        Assert.That(await host.Locator("#privateCards .card-rank").First.EvaluateAsync<double>(
            "element => parseFloat(getComputedStyle(element).fontSize)"), Is.GreaterThanOrEqualTo(25));
        Assert.That(await host.Locator("#privateCards .card-suit").First.EvaluateAsync<string>(
            "element => getComputedStyle(element).color"), Is.EqualTo(expectedCardColor));
        Assert.That(await host.Locator("#privateCards .playing-card").First.EvaluateAsync<string>(
            "element => getComputedStyle(element).backgroundColor"), Is.EqualTo("rgba(0, 0, 0, 0)"));
        Assert.That(await host.Locator("#privateCards .playing-card").First.EvaluateAsync<string>(
            "element => getComputedStyle(element).boxShadow"), Does.Contain("inset"));
        await firstCard.EvaluateAsync("element => Promise.all(element.getAnimations().map(animation => animation.finished))");
        await firstCard.HoverAsync();
        await Expect(firstCard).ToHaveCSSAsync("translate", "0px -8px");
        await Expect(firstCard).ToHaveCSSAsync("scale", "1.04");

        await host.SetViewportSizeAsync(390, 844);
        Assert.That(await host.Locator("#privateCards .playing-card").First.EvaluateAsync<double>(
            "element => parseFloat(getComputedStyle(element).height)"), Is.GreaterThanOrEqualTo(90));
        Assert.That(await host.Locator("#privateCards .card-rank").First.EvaluateAsync<double>(
            "element => parseFloat(getComputedStyle(element).fontSize)"), Is.GreaterThanOrEqualTo(22));

        await guest.Locator("#betAmount").FillAsync("10000");
        await guest.Locator("#betAction").ClickAsync();
        await Expect(host.Locator("#notifications")).ToContainTextAsync("Bob bet £10,000");
        await Expect(guest.Locator("#notifications .event-toast").Filter(new LocatorFilterOptions { HasText = "Bob bet £10,000" })).ToHaveCountAsync(1);
    }

    [Test]
    public async Task DisconnectQuitsSplitsStackAndFoldAwardsThePot()
    {
        var (host, code) = await CreatePlayerAsync("Alice");
        var guest = await NewPageAsync();
        await JoinAsync(guest, code, "Bob");
        var departing = await NewPageAsync();
        await JoinAsync(departing, code, "Charlie");
        var departingContext = departing.Context;
        _contexts.Remove(departingContext);
        await departingContext.CloseAsync();

        await Expect(host.Locator("#players .player-seat")).ToHaveCountAsync(2);
        await Expect(host.Locator("#players")).ToContainTextAsync("£1,500,000");
        await Expect(guest.Locator("#players")).ToContainTextAsync("£1,500,000");
        await Expect(host.Locator("#notifications")).ToContainTextAsync("Charlie left.");

        await host.Locator("#startHand").ClickAsync();
        await Expect(guest.Locator("#actionControls")).ToBeVisibleAsync();
        await guest.Locator("#betAmount").FillAsync("10000");
        await guest.Locator("#betAction").ClickAsync();
        await host.Locator("#callAction").ClickAsync();
        await Expect(guest.Locator("#actionControls")).ToBeVisibleAsync();
        await guest.Locator("#betAmount").FillAsync("10000");
        await guest.Locator("#betAction").ClickAsync();
        await host.Locator("#foldAction").ClickAsync();

        await Expect(host.Locator("#phaseLabel")).ToHaveTextAsync("Hand complete");
        await Expect(host.Locator("#players")).ToContainTextAsync("£1,440,000");
        await Expect(host.Locator("#players")).ToContainTextAsync("£1,560,000");
        Assert.That(await host.Locator("#players .player-seat").Nth(0).GetAttributeAsync("class"), Does.Not.Contain("cash-leader"));
        Assert.That(await host.Locator("#players .player-seat").Nth(1).GetAttributeAsync("class"), Does.Contain("cash-leader"));
        Assert.That(await host.Locator("#players .player-balance").Nth(0).EvaluateAsync<double>(
            "element => parseFloat(getComputedStyle(element).fontSize)"), Is.GreaterThan(16));
        await Expect(host.Locator("#notifications")).ToContainTextAsync("Bob won the hand");
    }

    [Test]
    public async Task RoomPersistsRejoinsByNameAndExpiresAfterTwentyFourHours()
    {
        var (host, code) = await CreatePlayerAsync("Alice");
        var file = Path.Combine(_projectRoot, "App_Data", "Games", $"{code}.json");
        Assert.That(File.Exists(file), Is.True);
        var saved = JsonNode.Parse(await File.ReadAllTextAsync(file))!;
        Assert.That(saved["Players"]![0]!["Name"]!.GetValue<string>(), Is.EqualTo("Alice"));
        Assert.That(saved["Players"]![0]!["Chips"]!.GetValue<long>(), Is.EqualTo(1_000_000));

        await StopServerAsync();
        await StartServerAsync();
        var restoredHost = await NewPageAsync();
        await JoinAsync(restoredHost, code, "Alice");
        await Expect(restoredHost.Locator("#players .player-seat")).ToHaveCountAsync(1);
        await Expect(restoredHost.Locator("#players")).ToContainTextAsync("£1,000,000");

        saved = JsonNode.Parse(await File.ReadAllTextAsync(file))!;
        saved["CreatedUtc"] = DateTimeOffset.UtcNow.AddHours(-25).ToString("O");
        await File.WriteAllTextAsync(file, saved.ToJsonString());
        await StopServerAsync();
        await StartServerAsync();

        var guest = await NewPageAsync();
        await guest.Locator("#playerName").FillAsync("Bob");
        await guest.Locator("#joinCode").FillAsync(code);
        await guest.Locator("#joinRoom").ClickAsync();
        await Expect(guest.Locator("#errorMessage")).ToContainTextAsync("expired");
        Assert.That(File.Exists(file), Is.False);
        Assert.That(await host.Locator("#roomCode").InnerTextAsync(), Is.EqualTo(code));
    }

    private async Task CheckStreetAsync(IPage firstToAct, IPage secondToAct)
    {
        await Expect(firstToAct.Locator("#actionControls")).ToBeVisibleAsync();
        await firstToAct.Locator("#checkAction").ClickAsync();
        await Expect(secondToAct.Locator("#actionControls")).ToBeVisibleAsync();
        await secondToAct.Locator("#checkAction").ClickAsync();
    }

    private async Task<(IPage Page, string Code)> CreatePlayerAsync(string name)
    {
        var page = await NewPageAsync();
        await page.Locator("#playerName").FillAsync(name);
        await page.Locator("#createRoom").ClickAsync();
        await page.Locator("#game").WaitForAsync();
        return (page, await page.Locator("#roomCode").InnerTextAsync());
    }

    private async Task JoinAsync(IPage page, string code, string name)
    {
        await page.Locator("#playerName").FillAsync(name);
        await page.Locator("#joinCode").FillAsync(code);
        await page.Locator("#joinRoom").ClickAsync();
        await page.Locator("#game").WaitForAsync();
    }

    private async Task<IPage> NewPageAsync()
    {
        var context = await _browser!.NewContextAsync();
        _contexts.Add(context);
        var page = await context.NewPageAsync();
        await page.GotoAsync(_baseUrl, new PageGotoOptions { WaitUntil = WaitUntilState.Load });
        return page;
    }

    private async Task StartServerAsync()
    {
        var startInfo = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = _projectRoot,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("run");
        startInfo.ArgumentList.Add("--no-build");
        startInfo.ArgumentList.Add("--no-launch-profile");
        startInfo.ArgumentList.Add("--project");
        startInfo.ArgumentList.Add(Path.Combine(_projectRoot, "Poker.csproj"));
        startInfo.ArgumentList.Add("--");
        startInfo.ArgumentList.Add("--urls");
        startInfo.ArgumentList.Add(_baseUrl);
        _server = Process.Start(startInfo) ?? throw new InvalidOperationException("Unable to start the poker web app.");

        using var client = new HttpClient();
        for (var attempt = 0; attempt < 120; attempt++)
        {
            if (_server.HasExited)
            {
                throw new InvalidOperationException("The poker web app exited before it became ready.");
            }

            try
            {
                using var response = await client.GetAsync(_baseUrl);
                if (response.IsSuccessStatusCode)
                {
                    return;
                }
            }
            catch (HttpRequestException)
            {
            }

            await Task.Delay(250);
        }

        throw new TimeoutException("The poker web app did not start in time.");
    }

    private async Task StopServerAsync()
    {
        if (_server is { HasExited: false })
        {
            _server.Kill(true);
            await _server.WaitForExitAsync();
        }

        _server?.Dispose();
        _server = null;
    }

    private static string FindProjectRoot()
    {
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Poker.csproj")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("Poker.csproj could not be located.");
    }
}
