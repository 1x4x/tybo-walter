using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Playwright;

namespace TyresoApartments;

public record Apartment(
    string Id,
    string Title,
    string Details,
    string Url,
    string[] Images,
    DateTimeOffset FirstSeen,
    DateTimeOffset LastSeen);

public record Snapshot(string Date, DateTimeOffset Updated, Apartment[] Apartments);

public sealed class ListingStore(IWebHostEnvironment environment, IConfiguration settings, ILogger<ListingStore> logger)
{
    private readonly SemaphoreSlim _syncGate = new(1, 1);
    private readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly TimeZoneInfo _stockholm = TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm");

    private string DataRoot => Path.Combine(environment.ContentRootPath, "Data");
    private string ImageRoot => Path.Combine(environment.WebRootPath, "images");
    private string Today => TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, _stockholm).ToString("yyyy-MM-dd");
    public string Status { get; private set; } = "Waiting for first synchronization";
    public bool IsSyncing { get; private set; }
    public DateTimeOffset? LastSuccessfulSync { get; private set; }

    public string[] Dates() => Directory.Exists(DataRoot)
        ? Directory.GetFiles(DataRoot, "????-??-??.json").Select(Path.GetFileNameWithoutExtension)
            .OfType<string>().OrderDescending().ToArray()
        : [];

    public async Task<Snapshot?> ReadAsync(string? date, CancellationToken ct = default)
    {
        if (date is null || !DateOnly.TryParseExact(date, "yyyy-MM-dd", out _))
            return null;
        var path = Path.Combine(DataRoot, date + ".json");
        if (!File.Exists(path)) return null;
        await using var stream = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<Snapshot>(stream, _json, ct);
    }

    private static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    private static bool IsValidListing(string value, Uri origin)
    {
        return Uri.TryCreate(value, UriKind.Absolute, out var url)
            && url.Scheme == Uri.UriSchemeHttps
            && url.Host.Equals(origin.Host, StringComparison.OrdinalIgnoreCase)
            && url.AbsolutePath.Contains("/ledigt/detalj/id/", StringComparison.OrdinalIgnoreCase);
    }

    public async Task SyncAsync(CancellationToken ct = default)
    {
        if (!await _syncGate.WaitAsync(0, ct)) return;
        IsSyncing = true;
        Status = "Synchronizing apartments…";
        try
        {
            Directory.CreateDirectory(DataRoot);
            Directory.CreateDirectory(ImageRoot);

            var source = settings["Scraper:SourceUrl"] ?? "https://www.bostadtyreso.se/ledigt/lagenhet";
            var origin = new Uri(source);
            var selector = settings["Scraper:ListingSelector"] ?? "a[href*='/ledigt/detalj/id/']";
            var imageSelector = settings["Scraper:ImageSelector"] ?? "main img";
            var imageLimit = Math.Clamp(settings.GetValue("Scraper:MaxImagesPerListing", 12), 0, 30);

            using var playwright = await Playwright.CreateAsync();
            await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
            var page = await browser.NewPageAsync();
            await page.GotoAsync(source, new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 45000 });
            await page.Locator(selector).First.WaitForAsync(new LocatorWaitForOptions { Timeout = 20000 });

            var urls = await page.Locator(selector).EvaluateAllAsync<string[]>(
                "els => [...new Set(els.map(e => e.href).filter(Boolean))]");
            var uniqueUrls = urls.Where(url => IsValidListing(url, origin)).Distinct().ToArray();
            if (uniqueUrls.Length == 0)
                throw new InvalidOperationException("No listing links found. Verify Scraper:ListingSelector.");

            var date = Today;
            var old = await ReadAsync(date, ct);
            var previous = (old?.Apartments ?? []).ToDictionary(x => x.Id);
            var fetched = new List<Apartment>();
            foreach (var url in uniqueUrls)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    await page.GotoAsync(url, new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 45000 });
                    await page.Locator("h1").First.WaitForAsync(new LocatorWaitForOptions { Timeout = 15000 });
                    var title = (await page.Locator("h1").First.InnerTextAsync()).Trim();
                    var main = page.Locator("main");
                    var details = await (await main.CountAsync() > 0 ? main.First : page.Locator("body")).InnerTextAsync();
                    var imageUrls = await page.Locator(imageSelector).EvaluateAllAsync<string[]>(
                        "els => [...new Set(els.map(e => e.currentSrc || e.src).filter(Boolean))]");
                    var images = new List<string>();

                    foreach (var imageUrl in imageUrls.Take(imageLimit))
                    {
                        if (!Uri.TryCreate(imageUrl, UriKind.Absolute, out var imageUri)
                            || imageUri.Scheme != Uri.UriSchemeHttps) continue;
                        try
                        {
                            var response = await page.APIRequest.GetAsync(imageUrl,
                                new APIRequestContextGetOptions { Timeout = 15000 });
                            if (!response.Ok) continue;
                            var mime = response.Headers.GetValueOrDefault("content-type", "").Split(';')[0];
                            var extension = mime switch
                            {
                                "image/jpeg" => ".jpg",
                                "image/png" => ".png",
                                "image/webp" => ".webp",
                                _ => null
                            };
                            if (extension is null) continue;
                            var bytes = await response.BodyAsync();
                            if (bytes.Length is 0 or > 10_000_000) continue;
                            var name = Hash(imageUrl) + extension;
                            var imagePath = Path.Combine(ImageRoot, name);
                            if (!File.Exists(imagePath))
                                await File.WriteAllBytesAsync(imagePath, bytes, ct);
                            images.Add("/images/" + name);
                        }
                        catch (PlaywrightException ex)
                        {
                            logger.LogWarning(ex, "Image download failed: {ImageUrl}", imageUrl);
                        }
                    }

                    var id = Hash(url);
                    var now = DateTimeOffset.UtcNow;
                    previous.TryGetValue(id, out var prior);
                    fetched.Add(new Apartment(id, title, details, url,
                        images.Count > 0 ? images.ToArray() : prior?.Images ?? [],
                        prior?.FirstSeen ?? now, now));
                }
                catch (PlaywrightException ex)
                {
                    logger.LogWarning(ex, "Failed to fetch apartment {Url}", url);
                }
                await Task.Delay(TimeSpan.FromMilliseconds(750), ct);
            }

            if (fetched.Count == 0)
                throw new InvalidOperationException("No apartments could be verified; existing JSON was preserved.");

            var merged = previous.Values.Concat(fetched).GroupBy(x => x.Id)
                .Select(group => group.Last()).OrderBy(x => x.Title).ToArray();
            var snapshot = new Snapshot(date, DateTimeOffset.UtcNow, merged);
            var path = Path.Combine(DataRoot, date + ".json");
            var temporary = path + ".tmp";
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(snapshot, _json), ct);
            File.Move(temporary, path, overwrite: true);
            LastSuccessfulSync = snapshot.Updated;
            Status = $"Saved {fetched.Count} verified listings on {date}.";
            logger.LogInformation("{Status}", Status);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Status = "Synchronization cancelled.";
        }
        catch (Exception ex)
        {
            Status = "Synchronization failed: " + ex.Message;
            logger.LogError(ex, "Apartment synchronization failed");
        }
        finally
        {
            IsSyncing = false;
            _syncGate.Release();
        }
    }
}

public sealed class SyncWorker(ListingStore store, IConfiguration settings, ILogger<SyncWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var interval = TimeSpan.FromMinutes(Math.Max(15, settings.GetValue("Scraper:IntervalMinutes", 120)));
        while (!ct.IsCancellationRequested)
        {
            await store.SyncAsync(ct);
            try { await Task.Delay(interval, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
        }
        logger.LogInformation("Apartment synchronization worker stopped");
    }
}
