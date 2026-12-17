using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using SpotySync;

namespace SpotySyncDesktop;

public sealed partial class MainWindow
{
    private InsightKind libraryKind = InsightKind.LikedMissingLocally;
    private string librarySearch = "";
    private QualityCheckResult? qualityCheck;

    private Control BuildLibraryPage()
    {
        var page = Ui.Column(16);
        page.Children.Add(Ui.Column(2, Ui.Title("Library"),
            Ui.Muted("Every song in your music folder, plus what's missing, unplaylisted, duplicated or below Premium quality.")));
        page.Children.Add(BuildQualityCard());

        var kinds = new List<(InsightKind Kind, string Label, int Count)>();
        if (report is not null && prepared is not null)
        {
            kinds.Add((InsightKind.AllSongs, "All songs", report.AllSongs.Count));
            kinds.Add((InsightKind.LikedMissingLocally, "Liked, not downloaded", report.LikedMissingLocally.Count));
            kinds.Add((InsightKind.Unplaylisted, "In no playlist", report.Unplaylisted.Count));
            kinds.Add((InsightKind.LikedNotInPlaylist, "Likes in no playlist", report.LikedNotInPlaylist.Count));
            kinds.Add((InsightKind.NoLocalPlaylist, "Not in a local playlist", report.NoLocalPlaylist.Count));
            kinds.Add((InsightKind.Duplicate, "Duplicates", report.Duplicates.Count));
        }
        else
            page.Children.Add(Ui.Card(Ui.Column(10, Ui.Muted("Build a sync preview to list all your songs and see what's missing or unplaylisted: it reads your music folder and Spotify."),
                Action("Build preview", PreviewAsync, primary: true))));
        if (qualityCheck is { Error.Length: 0, Low.Count: > 0 } check)
            kinds.Add((InsightKind.LowQuality, "Below Premium quality", check.Low.Count));
        if (kinds.Count == 0) return page;
        if (!kinds.Any(k => k.Kind == libraryKind)) libraryKind = kinds[0].Kind;

        var tabs = new WrapPanel();
        foreach (var (kind, label, count) in kinds)
        {
            var tab = Ui.Button($"{label}  {count:N0}", () => { libraryKind = kind; Refresh(); }, primary: kind == libraryKind);
            tab.Margin = new Thickness(0, 0, 8, 8);
            tabs.Children.Add(tab);
        }
        page.Children.Add(tabs);

        var rows = libraryKind == InsightKind.LowQuality ? QualityRows() : report!.Get(libraryKind);
        var words = librarySearch.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var visible = rows.Where(r => words.All(w => r.Artist.Contains(w, StringComparison.OrdinalIgnoreCase) || r.Title.Contains(w, StringComparison.OrdinalIgnoreCase)
            || r.Album.Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
        var search = new TextBox { Text = librarySearch, Watermark = "Search artist, title or album (Enter)", Width = 320 };
        search.KeyUp += (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) { librarySearch = search.Text ?? ""; Refresh(); } };
        var list = new ListBox
        {
            ItemsSource = visible, SelectionMode = SelectionMode.Multiple | SelectionMode.Toggle, Background = Brushes.Transparent, MaxHeight = 560,
            ItemTemplate = new FuncDataTemplate<InsightRow>((r, _) => r is null ? new TextBlock() : InsightRowView(r))
        };
        List<InsightRow> Selected() => list.SelectedItems?.OfType<InsightRow>().ToList() ?? new();

        var actions = Ui.Row(10, search);
        if (visible.Count > 0)
        {
            actions.Children.Add(Ui.Button("Select all", () => list.SelectAll()));
            actions.Children.Add(Ui.Button("Clear", () => list.UnselectAll()));
        }
        if (libraryKind == InsightKind.LowQuality)
        {
            var upgradable = visible.Where(r => r.SpotifyId.Length > 0).ToList();
            if (qualityCheck?.PremiumAvailable == true && upgradable.Count > 0)
            {
                actions.Children.Add(Action("Upgrade selected", () =>
                {
                    var picked = LowQualityFor(Selected());
                    if (picked.Count == 0) { SetResult("Select songs with a Spotify link first.", Pal.Warn); return Task.CompletedTask; }
                    return UpgradeQualityAsync(picked);
                }));
                actions.Children.Add(Action($"Upgrade all {upgradable.Count:N0}", () => UpgradeQualityAsync(LowQualityFor(upgradable)), primary: true));
            }
        }
        else if (libraryKind != InsightKind.AllSongs)
        {
            // every song on the All songs tab is already downloaded
            var downloadable = visible.Where(r => r.SpotifyUrl.Length > 0).ToList();
            if (downloadable.Count > 0)
            {
                actions.Children.Add(Action("Download selected", () =>
                {
                    var links = Selected().Where(r => r.SpotifyUrl.Length > 0).Select(r => r.SpotifyUrl).ToList();
                    if (links.Count == 0) { SetResult("Select songs to download first.", Pal.Warn); return Task.CompletedTask; }
                    return DownloadLinksAsync($"Downloading {links.Count} selected song(s)", links);
                }));
                actions.Children.Add(Action($"Download all {downloadable.Count:N0}", () => DownloadLinksAsync($"Downloading {downloadable.Count} song(s)", downloadable.Select(r => r.SpotifyUrl).ToList()), primary: true));
            }
        }
        if (visible.Any(r => r.Path.Length > 0))
            actions.Children.Add(Ui.Button("Save as M3U playlist", () =>
            {
                var picked = Selected();
                _ = SaveInsightPlaylistAsync(picked.Count > 0 ? picked : visible);
            }));
        page.Children.Add(actions);

        var shown = visible.Count == rows.Count ? $"{rows.Count:N0} song(s)" : $"{visible.Count:N0} of {rows.Count:N0} song(s) match the search";
        var countLine = Ui.Muted(shown + ". Click songs to select them.", 12);
        list.SelectionChanged += (_, _) =>
        {
            var selected = list.SelectedItems?.Count ?? 0;
            countLine.Text = shown + (selected > 0 ? $" · {selected:N0} selected." : ". Click songs to select them.");
        };
        page.Children.Add(countLine);
        page.Children.Add(Ui.Card(list, 8));
        return page;
    }

    // ------------------------------------------------------------------ audio quality
    private List<InsightRow> QualityRows() => qualityCheck?.Low.Select(item => new InsightRow
    {
        Kind = InsightKind.LowQuality, Artist = item.Track.Artist, Album = item.Track.Album, Path = item.Track.Path, SpotifyId = item.SpotifyId,
        Title = item.Track.Title.Length > 0 ? item.Track.Title : Path.GetFileNameWithoutExtension(item.Track.Path),
        DurationMs = item.Track.DurationMs, Size = item.Track.Size,
        Detail = $"{item.Kbps:0} kbps" + (item.CanUpgrade ? "" : " · no Spotify link")
    }).ToList() ?? new();

    /// <summary>The quality-check entries behind list rows (by file), keeping only songs that can be re-downloaded.</summary>
    private List<LowQualityTrack> LowQualityFor(IEnumerable<InsightRow> rows)
    {
        var paths = rows.Select(r => r.Path).ToHashSet(StringComparer.Ordinal);
        return qualityCheck?.Low.Where(item => item.CanUpgrade && paths.Contains(item.Track.Path)).ToList() ?? new();
    }

    private Control BuildQualityCard()
    {
        var column = Ui.Column(10, Ui.Heading("Audio quality"),
            Ui.Muted("Signed out, YouTube gives ~128 kbps audio; a signed-in YouTube Premium browser gets ~256 kbps. " +
                     "Check measures every song in your music folder (nothing is changed) and asks YouTube whether the better version is available to you."));
        var buttons = Ui.Row(10, Action(qualityCheck is null ? "Check quality" : "Check again", CheckQualityAsync, primary: qualityCheck is null));
        var check = qualityCheck;
        if (check is not null && check.Error.Length > 0)
            column.Children.Add(new TextBlock { Text = "The check failed: " + check.Error, Foreground = Pal.Warn, TextWrapping = TextWrapping.Wrap });
        else if (check is { Total: 0 })
            column.Children.Add(new TextBlock { Text = $"No audio files were found in {check.Folder}. Check the music folder in Settings.", Foreground = Pal.Warn, TextWrapping = TextWrapping.Wrap });
        else if (check is not null && check.Low.Count == 0)
            column.Children.Add(new TextBlock { Text = $"All {check.Total:N0} songs in {check.Folder} are Premium quality (~256 kbps).", Foreground = Pal.Ok, TextWrapping = TextWrapping.Wrap });
        else if (check is not null)
        {
            var noLink = check.Low.Count - check.Upgradable;
            column.Children.Add(Ui.Text($"{check.Low.Count:N0} of {check.Total:N0} songs are standard quality (average {check.AverageLowKbps:0} kbps). " +
                (noLink == 0 ? "All of them have a Spotify link, so they can be re-downloaded."
                    : $"{check.Upgradable:N0} have a Spotify link and can be re-downloaded; {noLink:N0} don't (ripped or added by hand), so they're listed but left alone.")));
            if (check.Upgradable > 0)
            {
                var (text, color) = check.PremiumAvailable switch
                {
                    true => ("Higher quality is available: YouTube is offering the ~256 kbps streams to your signed-in browser.", Pal.Ok),
                    false => ("Higher quality isn't available right now: YouTube isn't offering ~256 kbps to SpotySync. Sign in to YouTube (Premium) in the browser picked in Settings › Browser for YouTube Premium audio, then check again.", Pal.Warn),
                    null => ("Couldn't tell whether higher quality is available (see the Console for details).", Pal.Warn)
                };
                column.Children.Add(new TextBlock { Text = text, Foreground = color, TextWrapping = TextWrapping.Wrap });
                if (check.PremiumAvailable == true)
                    buttons.Children.Add(Action($"Upgrade all {check.Upgradable:N0}", () => UpgradeQualityAsync(check.Low.Where(item => item.CanUpgrade).ToList()), primary: true));
            }
            if (libraryKind != InsightKind.LowQuality)
                buttons.Children.Add(Ui.Button("Show them in the list", () => { libraryKind = InsightKind.LowQuality; librarySearch = ""; Refresh(); }));
        }
        column.Children.Add(buttons);
        return Ui.Card(column);
    }

    private Task CheckQualityAsync() => RunBusyAsync("Checking audio quality", async token =>
    {
        qualityCheck = await Task.Run(() => service.CheckQualityAsync(token));
        ReportQualityCheck();
    });

    private void ReportQualityCheck()
    {
        var check = qualityCheck!;
        SetResult(check.Error.Length > 0 ? "Quality check failed." :
            check.Total == 0 ? "No audio files found in the music folder." :
            check.Low.Count == 0 ? $"All {check.Total:N0} songs are Premium quality." :
            $"{check.Low.Count:N0} of {check.Total:N0} songs are below Premium quality" + (check.PremiumAvailable == true ? "; higher quality is available." : "."),
            check.Error.Length > 0 || check.Total == 0 || (check.Upgradable > 0 && check.PremiumAvailable != true) ? Pal.Warn : null);
        // show the result in the list straight away
        if (check.Low.Count > 0) { libraryKind = InsightKind.LowQuality; librarySearch = ""; }
        if (currentPage == "Library") Refresh();
    }

    private Task UpgradeQualityAsync(IReadOnlyList<LowQualityTrack> songs) => RunBusyAsync($"Upgrading {songs.Count:N0} low-quality song(s)", async token =>
    {
        var result = await Task.Run(() => service.UpgradeLowQualityAsync(token, songs));
        if (result.Error.Length > 0) AppendLog("WARNING: " + result.Error);
        downloadedThisRun += result.Upgraded;
        // measure again so the list shows what's left
        if (result.Upgraded > 0) qualityCheck = await Task.Run(() => service.CheckQualityAsync(token));
        if (qualityCheck is not null) ReportQualityCheck();
        SetResult(result.Summary, result.Success ? null : Pal.Warn);
    });

    private static Control InsightRowView(InsightRow row)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("2*,1.4*,*"), Margin = new Thickness(4, 2) };
        var name = new TextBlock { Text = row.DisplayName, Foreground = Pal.Ink, TextTrimming = TextTrimming.CharacterEllipsis };
        var album = new TextBlock { Text = row.Album, Foreground = Pal.Muted, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(12, 0, 0, 0) };
        var detail = new TextBlock { Text = row.Detail.Length > 0 ? row.Detail : row.Path.Length > 0 ? Path.GetFileName(row.Path) : "", Foreground = Pal.Dim, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(12, 0, 0, 0) };
        Grid.SetColumn(album, 1); Grid.SetColumn(detail, 2);
        grid.Children.Add(name); grid.Children.Add(album); grid.Children.Add(detail);
        return grid;
    }

    private async Task SaveInsightPlaylistAsync(IReadOnlyList<InsightRow> rows)
    {
        var folder = settings.ResolvePath(settings.M3uFolder);
        Directory.CreateDirectory(folder);
        var start = await StorageProvider.TryGetFolderFromPathAsync(folder);
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save as playlist", SuggestedFileName = "SpotySync - " + libraryKind + ".m3u8", DefaultExtension = "m3u8", SuggestedStartLocation = start
        });
        var path = file?.TryGetLocalPath();
        if (path is null) return;
        LibraryInsights.WriteM3u(path, rows.Where(r => r.Path.Length > 0));
        SetResult("Saved " + Path.GetFileName(path) + ".");
    }

    // ------------------------------------------------------------------ Download page
    private Control BuildDownloadPage()
    {
        var page = Ui.Column(16);
        page.Children.Add(Ui.Column(2, Ui.Title("Download"),
            Ui.Muted("Paste Spotify songs, albums or playlists, or YouTube links. One per line.")));
        var links = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 150, Watermark = "https://open.spotify.com/track/…\nhttps://open.spotify.com/playlist/…\nhttps://music.youtube.com/watch?v=…" };
        page.Children.Add(Ui.Card(Ui.Column(10, links, Action("Download", () =>
        {
            var parsed = ParseLinks(links.Text);
            if (parsed.Count == 0) { SetResult("Paste at least one link.", Pal.Warn); return Task.CompletedTask; }
            return DownloadLinksAsync($"Downloading {parsed.Count} link(s)", parsed);
        }, primary: true))));

        // songs YouTube Music didn't have
        var missing = NotFoundSongs.Load(settings).Songs.Values.OrderBy(s => s.Artists, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.Title, StringComparer.OrdinalIgnoreCase).ToList();
        var section = Ui.Column(10, Ui.Heading($"Not on YouTube Music ({missing.Count})"),
            Ui.Muted("YouTube Music's search found no match for these, so later downloads leave them out for 30 days. Paste a YouTube link next to a song to download that video instead, or search them all again."));
        var fields = new Dictionary<string, TextBox>();
        foreach (var song in missing.Take(400))
        {
            var field = new TextBox { Text = song.ManualUrl, Watermark = "YouTube link", Width = 320 };
            fields[song.SpotifyId] = field;
            var name = new TextBlock { Text = song.DisplayName, Foreground = Pal.Ink, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto") };
            var searchButton = Ui.Button("Search", () => Ui.Open("https://music.youtube.com/search?q=" + Uri.EscapeDataString(song.DisplayName)));
            var forget = Ui.Button("Forget", () => { NotFoundSongs.Forget(settings, [song.SpotifyId]); Refresh(); });
            searchButton.Margin = forget.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(field, 1); Grid.SetColumn(searchButton, 2); Grid.SetColumn(forget, 3);
            row.Children.Add(name); row.Children.Add(field); row.Children.Add(searchButton); row.Children.Add(forget);
            section.Children.Add(row);
        }
        if (missing.Count > 0)
        {
            section.Children.Add(Ui.Row(10,
                Action("Save links and download them", () =>
                {
                    foreach (var (id, field) in fields) NotFoundSongs.SetManualUrl(settings, id, (field.Text ?? "").Trim());
                    var linked = missing.Where(s => fields.TryGetValue(s.SpotifyId, out var f) && (f.Text ?? "").Trim().StartsWith("http", StringComparison.OrdinalIgnoreCase))
                        .Select(s => s.SpotifyUrl).ToList();
                    if (linked.Count == 0) { SetResult("Paste a YouTube link next to a song first.", Pal.Warn); return Task.CompletedTask; }
                    return DownloadLinksAsync($"Downloading {linked.Count} song(s) from your YouTube links", linked);
                }, primary: true),
                Action("Search all again", () =>
                {
                    // clearing the last search date lets the download include them again
                    NotFoundSongs.Update(settings, l => { foreach (var s in l.Songs.Values) s.LastTried = DateTimeOffset.MinValue; });
                    return DownloadLinksAsync($"Searching {missing.Count} song(s) again", missing.Select(s => s.SpotifyUrl).ToList());
                })));
        }
        page.Children.Add(Ui.Card(section));
        return page;
    }

    private static List<string> ParseLinks(string? text) =>
        (text ?? "").Split(new[] { '\n', '\r', ' ', '\t', ',' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Trim()).Where(x => x.StartsWith("http", StringComparison.OrdinalIgnoreCase) || x.StartsWith("spotify:", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}
