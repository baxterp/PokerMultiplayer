using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using NUnit.Framework;
using static Microsoft.Playwright.Assertions;

namespace Poker.BrowserTests;

/// <summary>Browser tests for the "Play solo vs. two bots" mode.</summary>
[TestFixture]
[NonParallelizable]
public sealed class SoloBrowserTests
{
    private const long StartingChips = 1_000_000;
    private readonly List<IBrowserContext> _contexts = [];
    private Process? _server;
    private IPlaywright? _playwright;
    private IBrowser? _browser;
    private string _baseUrl = string.Empty;

    [OneTimeSetUp]
    public async Task StartApplicationAndBrowser()
    {
        var root = FindProjectRoot();
        var games = Path.Combine(root, "App_Data", "Games");
        if (Directory.Exists(games))
        {
            Directory.Delete(games, true);
        }

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        _baseUrl = $"http://127.0.0.1:{port}";

        var startInfo = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = root,
            UseShellExecute = false,
            CreateNoWindow = true,
            ArgumentList =
            {
                "run", "--no-build", "--no-launch-profile", "--project", Path.Combine(root, "Poker.csproj"),
                "--", "--urls", _baseUrl
            }
        };
        _server = Process.Start(startInfo) ?? throw new InvalidOperationException("Unable to start the web app.");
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
                    break;
                }
            }
            catch (HttpRequestException)
            {
            }

            await Task.Delay(250);
        }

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
        if (_server is { HasExited: false })
        {
            _server.Kill(true);
            await _server.WaitForExitAsync();
        }

        _server?.Dispose();
    }

    [Test]
    public async Task LobbyOffersSoloModeAndRejectsInvalidNames()
    {
        var page = await NewPageAsync();
        await Expect(page.Locator("#createSoloGame")).ToBeVisibleAsync();
        await Expect(page.Locator("#createSoloGame")).ToContainTextAsync("bots");

        await page.Locator("#createSoloGame").ClickAsync();
        await Expect(page.Locator("#errorMessage")).ToContainTextAsync("Enter a name");
        await Expect(page.Locator("#game")).ToBeHiddenAsync();

        await page.Locator("#playerName").FillAsync(new string('x', 24));
        await page.Locator("#playerName").EvaluateAsync("e => { e.removeAttribute('maxlength'); e.value = 'y'.repeat(25); }");
        await page.Locator("#createSoloGame").ClickAsync();
        await Expect(page.Locator("#errorMessage")).ToContainTextAsync("between 1 and 24");
        await Expect(page.Locator("#game")).ToBeHiddenAsync();

        await page.Locator("#playerName").FillAsync("   ");
        await page.Locator("#createSoloGame").ClickAsync();
        await Expect(page.Locator("#errorMessage")).ToContainTextAsync("Enter a name");
    }

    [Test]
    public async Task SoloTableShowsYouAndTwoBotsWithNoRoomCode()
    {
        var (page, errors) = await StartSoloAsync("Alice");
        await Expect(page.Locator("#roomCodeLabel")).ToHaveTextAsync("SOLO TABLE");
        await Expect(page.Locator("#roomCode")).ToHaveTextAsync("You vs. two bots");
        await Expect(page.Locator("#copyCode")).ToBeHiddenAsync();
        await Expect(page.Locator("#waitingMessage")).ToBeHiddenAsync();
        await Expect(page.Locator("#notifications")).ToContainTextAsync("Solo table ready");
        await Expect(page.Locator("#players .player-seat")).ToHaveCountAsync(3);
        await Expect(page.Locator("#players .player-seat").First).ToContainTextAsync("Alice (you)");
        await Expect(page.Locator("#players .player-seat", new() { HasText = "Bot" })).ToHaveCountAsync(2);
        await Expect(page.Locator("#players")).ToContainTextAsync("£1,000,000");
        await Expect(page.Locator("#startHand")).ToBeVisibleAsync();
        await Expect(page.Locator("#startHand")).ToBeEnabledAsync();
        await Expect(page.Locator("#startHand")).ToHaveTextAsync("Start hand");
        await Expect(page.Locator("#phaseLabel")).ToHaveTextAsync("Waiting for players");
        await Expect(page.Locator("#handNumber")).ToHaveTextAsync("No hand started");
        await Expect(page.Locator("#actionControls")).ToBeHiddenAsync();
        await Expect(page.Locator("#equityMeter")).ToBeHiddenAsync();
        Assert.That(errors, Is.Empty);
    }

    [Test]
    public async Task BotNamesNeverCollideWithThePlayersName()
    {
        foreach (var name in new[] { "Avery", "avery", "KAI" })
        {
            var (page, _) = await StartSoloAsync(name);
            var names = await page.Locator("#players .player-seat strong").AllInnerTextsAsync();
            Assert.That(names.Select(n => n.Replace(" (you)", "").ToLowerInvariant()).Distinct().Count(), Is.EqualTo(3), string.Join(",", names));
        }
    }

    [Test]
    public async Task StartingAHandPostsAntesDealsPrivateCardsAndHidesBotCards()
    {
        var (page, errors) = await StartSoloAsync("Alice");
        await page.Locator("#startHand").ClickAsync();
        await Expect(page.Locator("#handNumber")).ToHaveTextAsync("Hand 1");
        await Expect(page.Locator("#privateCards .playing-card")).ToHaveCountAsync(2);
        await Expect(page.Locator("#privateBestHand")).ToBeVisibleAsync();
        await Expect(page.Locator("#equityMeter")).ToBeVisibleAsync();
        await Expect(page.Locator("#startHand")).ToBeHiddenAsync();
        await Expect(page.Locator("#notifications")).ToContainTextAsync("Hand 1 started");

        // Bots are not revealed during play.
        var bots = page.Locator("#players .player-seat", new() { HasText = "Bot" });
        for (var i = 0; i < 2; i++)
        {
            await Expect(bots.Nth(i).Locator(".playing-card")).ToHaveCountAsync(0);
            await Expect(bots.Nth(i).Locator(".best-hand-label")).ToHaveCountAsync(0);
        }

        // Human sees own cards on their seat.
        await Expect(page.Locator("#players .player-seat").First.Locator(".playing-card")).ToHaveCountAsync(2);
        await WaitForMyTurnOrEndAsync(page);
        Assert.That(await TotalChipsAsync(page) + await PotAsync(page), Is.EqualTo(3 * StartingChips));
        Assert.That(errors, Is.Empty);
    }

    [Test]
    public async Task BotsActAutomaticallyAndTheTurnComesBackToThePlayer()
    {
        var (page, errors) = await StartSoloAsync("Alice");
        await page.Locator("#startHand").ClickAsync();
        // The human is the button so a bot acts first; announcements must mention a bot.
        await Expect(page.Locator("#notifications")).ToContainTextAsync(new Regex(@"\(bot\) (checked|called|bet|raised|folded)"),
            new() { Timeout = 15_000 });
        await WaitForMyTurnOrEndAsync(page);
        if (await page.Locator("#actionControls").IsVisibleAsync())
        {
            await Expect(page.Locator("#players .player-seat.current-turn")).ToContainTextAsync("Alice (you)");
        }

        Assert.That(errors, Is.Empty);
    }

    [Test]
    public async Task ActionButtonsEnableAndDisableCorrectlyForCheckVersusCall()
    {
        var (page, errors) = await StartSoloAsync("Alice");
        await page.Locator("#startHand").ClickAsync();
        for (var step = 0; step < 12 && !await HandIsCompleteAsync(page); step++)
        {
            if (!await WaitForMyTurnOrEndAsync(page))
            {
                break;
            }

            var checkEnabled = await page.Locator("#checkAction").IsEnabledAsync();
            var callEnabled = await page.Locator("#callAction").IsEnabledAsync();
            Assert.That(checkEnabled ^ callEnabled, Is.True, "Exactly one of Check or Call must be available.");
            await ActAsync(page, () => Task.FromResult(checkEnabled ? "#checkAction" : "#callAction"));
        }

        Assert.That(errors, Is.Empty);
    }

    [Test]
    public async Task BetBelowMinimumIsRejectedAndOverStackBetIsDisabled()
    {
        var (page, errors) = await StartSoloAsync("Alice");
        await page.Locator("#startHand").ClickAsync();
        Assert.That(await WaitForOpeningTurnAsync(page), Is.True, "Never got an opening decision.");
        var pot = await PotAsync(page);

        await page.Locator("#betAmount").FillAsync("1000");
        await page.Locator("#betAction").ClickAsync();
        await Expect(page.Locator("#errorMessage")).ToContainTextAsync("at least £50,000");
        Assert.That(await PotAsync(page), Is.EqualTo(pot));

        await page.Locator("#betAmount").FillAsync("999999999");
        await Expect(page.Locator("#betAction")).ToBeDisabledAsync();
        await page.Locator("#betAmount").FillAsync("");
        await Expect(page.Locator("#betAction")).ToBeDisabledAsync();
        Assert.That(errors, Is.Empty);
    }

    [Test]
    public async Task RaiseBoxPrefillsMinimumRaiseAndTooSmallRaiseShowsFriendlyMessage()
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var (page, errors) = await StartSoloAsync("Alice");
            await page.Locator("#startHand").ClickAsync();
            for (var step = 0; step < 6 && await WaitForMyTurnOrEndAsync(page); step++)
            {
                if (await page.Locator("#betAction").InnerTextAsync() == "Raise")
                {
                    var min = await page.Locator("#betAmount").GetAttributeAsync("min");
                    Assert.That(await page.Locator("#betAmount").InputValueAsync(), Is.EqualTo(min), "Raise box should hold the minimum raise.");
                    var pot = await PotAsync(page);
                    await page.Locator("#betAmount").FillAsync((long.Parse(min!) - 1000).ToString());
                    await page.Locator("#betAction").ClickAsync();
                    var message = await page.Locator("#errorMessage").InnerTextAsync();
                    Assert.That(message, Does.StartWith("The minimum raise is to £"));
                    Assert.That(message, Does.Not.Contain("Exception").And.Not.Contain("invoking"));
                    Assert.That(await PotAsync(page), Is.EqualTo(pot));
                    // Calling resets the box to the standard minimum bet.
                    await page.Locator("#callAction").ClickAsync();
                    await Expect(page.Locator("#betAmount")).ToHaveValueAsync("50000", new() { Timeout = 15_000 });
                    Assert.That(errors, Is.Empty);
                    return;
                }

                await ActAsync(page, () => Task.FromResult("#callAction"));
            }
        }

        Assert.Inconclusive("The bots never raised in 8 hands.");
    }

    [Test]
    public async Task FoldingEndsTheHandAndAwardsChipsToABot()
    {
        var (page, errors) = await StartSoloAsync("Alice");
        await page.Locator("#startHand").ClickAsync();
        Assert.That(await WaitForMyTurnOrEndAsync(page), Is.True);
        await page.Locator("#foldAction").ClickAsync();

        // Bots may still play out the rest of the hand, but eventually it completes.
        await Expect(page.Locator("#phaseLabel")).ToHaveTextAsync("Hand complete", new() { Timeout = 30_000 });
        await Expect(page.Locator("#winnerModal")).ToBeVisibleAsync();
        await Expect(page.Locator("#winnerTitle")).ToHaveTextAsync("Hand complete");
        await Expect(page.Locator("#winnerMessage")).Not.ToContainTextAsync("Alice wins");
        await Expect(page.Locator("#players .player-seat").First).ToContainTextAsync("Folded");
        Assert.That(await TotalChipsAsync(page), Is.EqualTo(3 * StartingChips));
        Assert.That(errors, Is.Empty);
    }

    [Test]
    public async Task PlayerCanCheckAndCallThroughManyHandsWithChipsConserved()
    {
        var (page, errors) = await StartSoloAsync("Alice");
        for (var hand = 1; hand <= 4; hand++)
        {
            await page.Locator("#startHand").ClickAsync();
            await Expect(page.Locator("#handNumber")).ToHaveTextAsync($"Hand {hand}");
            await PlayHandPassivelyAsync(page);
            await Expect(page.Locator("#phaseLabel")).ToHaveTextAsync(new Regex("Hand complete|Game over"), new() { Timeout = 60_000 });
            if (await page.Locator("#communityCards .playing-card").CountAsync() > 0)
            {
                // A showdown reached the river unless everyone else folded.
                Assert.That(await page.Locator("#communityCards .playing-card").CountAsync(), Is.AnyOf(0, 3, 4, 5));
            }

            await Expect(page.Locator("#potLabel")).ToHaveTextAsync("Pot £0");
            Assert.That(await TotalChipsAsync(page), Is.EqualTo(3 * StartingChips), $"after hand {hand}");
            if (await page.Locator("#winnerModal").EvaluateAsync<bool>("d => d.open"))
            {
                await page.Locator("#closeWinnerModal").ClickAsync();
            }

            if (await IsGameOverAsync(page))
            {
                break;
            }

            await Expect(page.Locator("#startHand")).ToHaveTextAsync("Deal next hand");
        }

        Assert.That(errors, Is.Empty);
    }

    [Test]
    public async Task ShowdownRevealsBotCardsAndBestHands()
    {
        var (page, errors) = await StartSoloAsync("Alice");
        for (var hand = 1; hand <= 8; hand++)
        {
            await page.Locator("#startHand").ClickAsync();
            await Expect(page.Locator("#handNumber")).ToHaveTextAsync($"Hand {hand}");
            await PlayHandPassivelyAsync(page);
            await Expect(page.Locator("#phaseLabel")).ToHaveTextAsync(new Regex("Hand complete|Game over"), new() { Timeout = 60_000 });
            var board = await page.Locator("#communityCards .playing-card").CountAsync();
            if (board == 5)
            {
                var revealed = await page.Locator("#players .player-seat:not(:has-text('Folded')) .playing-card").CountAsync();
                Assert.That(revealed, Is.GreaterThanOrEqualTo(4), "Bot cards should be revealed at showdown.");
                Assert.That(await page.Locator("#players .best-hand-label").CountAsync(), Is.GreaterThanOrEqualTo(2));
                Assert.That(errors, Is.Empty);
                return;
            }

            if (await page.Locator("#winnerModal").EvaluateAsync<bool>("d => d.open"))
            {
                await page.Locator("#closeWinnerModal").ClickAsync();
            }

            if (await IsGameOverAsync(page))
            {
                break;
            }
        }

        Assert.Inconclusive("No hand reached a five-card showdown.");
    }

    [Test]
    public async Task GoingAllInAgainstBotsResolvesTheHandAndEventuallyEndsTheGame()
    {
        var (page, errors) = await StartSoloAsync("Alice");
        for (var hand = 1; hand <= 12; hand++)
        {
            await page.Locator("#startHand").ClickAsync();
            await Expect(page.Locator("#handNumber")).ToHaveTextAsync($"Hand {hand}");
            var guard = 0;
            while (!await HandIsCompleteAsync(page) && guard++ < 20)
            {
                if (!await WaitForMyTurnOrEndAsync(page))
                {
                    break;
                }

                await ActAsync(page, async () =>
                {
                    var max = await page.Locator("#betAmount").GetAttributeAsync("max") ?? "0";
                    await page.Locator("#betAmount").FillAsync(max);
                    if (await page.Locator("#betAction").IsEnabledAsync())
                    {
                        return "#betAction";
                    }

                    return await page.Locator("#callAction").IsEnabledAsync() ? "#callAction" : "#checkAction";
                });
            }

            await Expect(page.Locator("#phaseLabel")).ToHaveTextAsync(new Regex("Hand complete|Game over"), new() { Timeout = 60_000 });
            Assert.That(await TotalChipsAsync(page), Is.EqualTo(3 * StartingChips));
            if (await IsGameOverAsync(page))
            {
                await Expect(page.Locator("#winnerModal")).ToBeVisibleAsync();
                await Expect(page.Locator("#winnerTitle")).ToHaveTextAsync("Game over");
                await Expect(page.Locator("#startHand")).ToBeHiddenAsync();
                await Expect(page.Locator("#actionControls")).ToBeHiddenAsync();
                Assert.That(errors, Is.Empty);
                return;
            }

            if (await page.Locator("#winnerModal").EvaluateAsync<bool>("d => d.open"))
            {
                await page.Locator("#closeWinnerModal").ClickAsync();
            }
        }

        Assert.Inconclusive("Game did not finish within 12 all-in hands.");
    }

    [Test]
    public async Task ClosingWinnerModalReturnsToTheTableAndNextHandCanBeDealt()
    {
        var (page, errors) = await StartSoloAsync("Alice");
        await page.Locator("#startHand").ClickAsync();
        Assert.That(await WaitForMyTurnOrEndAsync(page), Is.True);
        await page.Locator("#foldAction").ClickAsync();
        await Expect(page.Locator("#winnerModal")).ToBeVisibleAsync(new() { Timeout = 30_000 });
        await page.Locator("#closeWinnerModal").ClickAsync();
        await Expect(page.Locator("#winnerModal")).Not.ToBeVisibleAsync();
        await Expect(page.Locator("#startHand")).ToHaveTextAsync("Deal next hand");
        await page.Locator("#startHand").ClickAsync();
        await Expect(page.Locator("#handNumber")).ToHaveTextAsync("Hand 2");
        await Expect(page.Locator("#privateCards .playing-card")).ToHaveCountAsync(2);
        Assert.That(errors, Is.Empty);
    }

    [Test]
    public async Task RefreshingTheBrowserAbandonsTheSoloGameAndANewOneCanBeStarted()
    {
        var (page, _) = await StartSoloAsync("Alice");
        await page.Locator("#startHand").ClickAsync();
        await Expect(page.Locator("#privateCards .playing-card")).ToHaveCountAsync(2);
        await page.ReloadAsync();
        await Expect(page.Locator("#lobby")).ToBeVisibleAsync();
        await Expect(page.Locator("#game")).ToBeHiddenAsync();

        await page.Locator("#playerName").FillAsync("Alice");
        await page.Locator("#createSoloGame").ClickAsync();
        await Expect(page.Locator("#game")).ToBeVisibleAsync();
        await Expect(page.Locator("#handNumber")).ToHaveTextAsync("No hand started");
        await Expect(page.Locator("#players .player-seat")).ToHaveCountAsync(3);
        await Expect(page.Locator("#players")).Not.ToContainTextAsync("Disconnected");
        await page.Locator("#startHand").ClickAsync();
        await Expect(page.Locator("#handNumber")).ToHaveTextAsync("Hand 1");
    }

    [Test]
    public async Task TwoSoloGamesRunIndependently()
    {
        var (one, errorsOne) = await StartSoloAsync("Alice");
        var (two, errorsTwo) = await StartSoloAsync("Bob");
        await one.Locator("#startHand").ClickAsync();
        await Expect(one.Locator("#handNumber")).ToHaveTextAsync("Hand 1");
        await Expect(two.Locator("#handNumber")).ToHaveTextAsync("No hand started");
        await Expect(two.Locator("#startHand")).ToBeVisibleAsync();
        await two.Locator("#startHand").ClickAsync();
        await Expect(two.Locator("#handNumber")).ToHaveTextAsync("Hand 1");
        await Expect(two.Locator("#players")).Not.ToContainTextAsync("Alice");
        Assert.That(errorsOne.Concat(errorsTwo), Is.Empty);
    }

    [Test]
    public async Task MobileViewportKeepsSoloControlsUsable()
    {
        var (page, errors) = await StartSoloAsync("Alice");
        await page.SetViewportSizeAsync(375, 667);
        await page.Locator("#startHand").ClickAsync();
        Assert.That(await WaitForMyTurnOrEndAsync(page), Is.True);
        foreach (var id in new[] { "#checkAction", "#callAction", "#betAction", "#foldAction" })
        {
            var box = await page.Locator(id).BoundingBoxAsync();
            Assert.That(box, Is.Not.Null, id);
            Assert.That(box!.Width, Is.GreaterThan(30), id);
            Assert.That(box.X + box.Width, Is.LessThanOrEqualTo(375 + 1), $"{id} overflows the viewport");
        }

        var overflow = await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth > window.innerWidth + 1");
        Assert.That(overflow, Is.False, "Page scrolls horizontally on mobile.");
        Assert.That(errors, Is.Empty);
    }

    // ---- helpers -------------------------------------------------------------------------

    private async Task<(IPage Page, List<string> Errors)> StartSoloAsync(string name)
    {
        var page = await NewPageAsync();
        var errors = new List<string>();
        page.PageError += (_, error) => errors.Add(error);
        page.Console += (_, message) =>
        {
            if (message.Type == "error")
            {
                errors.Add(message.Text);
            }
        };
        await page.Locator("#playerName").FillAsync(name);
        await page.Locator("#createSoloGame").ClickAsync();
        await page.Locator("#game").WaitForAsync();
        return (page, errors);
    }

    private async Task PlayHandPassivelyAsync(IPage page)
    {
        for (var step = 0; step < 25; step++)
        {
            if (!await WaitForMyTurnOrEndAsync(page))
            {
                return;
            }

            await ActAsync(page, async () =>
                await page.Locator("#checkAction").IsEnabledAsync() ? "#checkAction" : "#callAction");
        }
    }

    private static async Task<string> SignatureAsync(IPage page) =>
        await page.EvaluateAsync<string>(
            "() => [phaseLabel.textContent, handNumber.textContent, potLabel.textContent, gameMessage.textContent, " +
            "communityCards.children.length, players.textContent].join('|')");

    /// <summary>Clicks one action button, then waits for the table state to change so a stale panel is never re-used.</summary>
    private static async Task ActAsync(IPage page, Func<Task<string>> chooseButton)
    {
        var before = await SignatureAsync(page);
        try
        {
            await page.Locator(await chooseButton()).ClickAsync(new() { Timeout = 4_000 });
        }
        catch (TimeoutException)
        {
            return; // panel was stale; the caller's loop re-evaluates
        }

        for (var i = 0; i < 100 && await SignatureAsync(page) == before; i++)
        {
            await Task.Delay(100);
        }
    }

    /// <summary>True when it's the human's turn; false if the hand/game ended first.</summary>
    private static async Task<bool> WaitForMyTurnOrEndAsync(IPage page)
    {
        var deadline = DateTime.UtcNow.AddSeconds(45);
        while (DateTime.UtcNow < deadline)
        {
            if (await page.Locator("#actionControls").IsVisibleAsync())
            {
                // The action panel can appear a frame before the Check/Call buttons settle.
                await Task.Delay(100);
                if (await page.Locator("#actionControls").IsVisibleAsync())
                {
                    return true;
                }
            }

            if (await HandIsCompleteAsync(page))
            {
                return false;
            }

            await Task.Delay(150);
        }

        Assert.Fail("Timed out waiting for the player's turn or the end of the hand.");
        return false;
    }

    private static async Task<bool> WaitForOpeningTurnAsync(IPage page)
    {
        for (var attempt = 0; attempt < 6; attempt++)
        {
            if (!await WaitForMyTurnOrEndAsync(page))
            {
                return false;
            }

            if (await page.Locator("#betAction").InnerTextAsync() == "Bet")
            {
                return true;
            }

            await ActAsync(page, () => Task.FromResult("#callAction"));
        }

        return false;
    }

    private static async Task<bool> HandIsCompleteAsync(IPage page)
    {
        var phase = await page.Locator("#phaseLabel").InnerTextAsync();
        return phase is "Hand complete" or "Game over";
    }

    private static async Task<bool> IsGameOverAsync(IPage page) =>
        await page.Locator("#phaseLabel").InnerTextAsync() == "Game over" ||
        await page.Locator("#winnerTitle").InnerTextAsync() == "Game over";

    private static async Task<long> PotAsync(IPage page) => ParseMoney(await page.Locator("#potLabel").InnerTextAsync());

    private static async Task<long> TotalChipsAsync(IPage page) =>
        (await page.Locator("#players .player-balance").AllInnerTextsAsync()).Sum(ParseMoney);

    private static long ParseMoney(string text) => long.Parse(Regex.Replace(text, "[^0-9]", ""));

    private async Task<IPage> NewPageAsync()
    {
        var context = await _browser!.NewContextAsync();
        _contexts.Add(context);
        var page = await context.NewPageAsync();
        await page.GotoAsync(_baseUrl, new PageGotoOptions { WaitUntil = WaitUntilState.Load });
        return page;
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
