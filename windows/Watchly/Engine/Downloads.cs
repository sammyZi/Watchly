using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using MonoTorrent;
using MonoTorrent.Client;
using Watchly.Core;

namespace Watchly.Engine;

/// <summary>An unfinished transfer to pick up after the app is closed. See src/lib/downloadJob.ts.</summary>
public sealed record DownloadJob
{
    public string Uri { get; init; } = "";
    public List<int> FileIndices { get; init; } = new();
    /// <summary>Full list so skipped episodes still show after a restart.</summary>
    public List<int>? QueueIndices { get; init; }
    public List<int>? SavedIndices { get; init; }
    public int? Season { get; init; }
    /// <summary>Resolve the file on start: an SxxEyy tag, or "best" for the feature.</summary>
    public string? Auto { get; init; }
    /// <summary>Every file in the torrent — a torrent added by hand, BitTorrent-style.</summary>
    public bool All { get; init; }
    public string? Title { get; init; }
    public string? TitleName { get; init; }
    public string? Poster { get; init; }
    public string? Imdb { get; init; }
    public string? Kind { get; init; }
    public bool Paused { get; init; }
    /// <summary>Episodes one after another, first first — the phone's In order — rather than all at once.</summary>
    public bool InOrder { get; init; }
    /// <summary>
    /// Its folder in the stream cache, when it was started from the player and took over the stream's torrent: what it
    /// has is there until each file is done and copied out. Null for one that writes to the downloads folder.
    /// </summary>
    public string? InCache { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string Label => TitleName ?? Title ?? "Download";
}

public sealed partial class QueueFile : ObservableObject
{
    public required int Index { get; init; }
    public required string Name { get; init; }
    public required long Size { get; init; }

    /// <summary>Off | Queued | Downloading | Done</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsOff), nameof(IsDone), nameof(IsActive), nameof(Detail))]
    string state = "Queued";

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Detail))]
    double percent;

    public bool IsOff => State == "Off";
    public bool IsDone => State == "Done";
    public bool IsActive => State == "Downloading";

    public string Mark
    {
        get
        {
            var n = Search.ParseEpisode(Name)?.Episode ?? Search.ParseAbsolute(Name);
            return (n ?? Index + 1).ToString("00");
        }
    }

    public string Title
    {
        get
        {
            var at = Search.ParseEpisode(Name);
            if (at is null) return Search.ParseAbsolute(Name) is int n ? $"Episode {n}" : Path.GetFileNameWithoutExtension(Name);
            return at.Value.Season == 0 ? $"Special {at.Value.Episode}" : $"Episode {at.Value.Episode}";
        }
    }

    public string Detail => State switch
    {
        "Off" => $"Skipped · {Format.Bytes(Size)}",
        "Done" => $"Done · {Format.Bytes(Size)}",
        "Downloading" => $"{Math.Round(Percent)}% · {Format.Bytes(Size)}",
        _ => Format.Bytes(Size),
    };
}

public sealed partial class ActiveDownload : ObservableObject
{
    public DownloadJob Job { get; set; }
    internal TorrentManager? Manager { get; set; }
    internal TorrentMeta? Meta { get; set; }
    internal HashSet<int> Wanted { get; } = new();
    internal HashSet<int> SavedSet { get; } = new();
    internal string SaveDir { get; set; } = "";
    /// <summary>A finished file couldn't be copied from the stream cache to the downloads folder (a full disk): <see cref="Error"/> says so.</summary>
    internal bool CopyFailed { get; set; }
    /// <summary>More asked for out of this torrent before it had started: each joins it, by its own season or tag, once it has.</summary>
    internal List<DownloadJob> Waiting { get; } = new();

    public ActiveDownload(DownloadJob job)
    {
        Job = job;
        headline = job.Label;
        inOrder = job.InOrder;
        foreach (var i in job.FileIndices) Wanted.Add(i);
        foreach (var i in job.SavedIndices ?? new()) SavedSet.Add(i);
    }

    public ObservableCollection<QueueFile> Queue { get; } = new();

    [ObservableProperty] string headline;
    [ObservableProperty] string stage = "Getting the file list…";
    [ObservableProperty] string counts = "";
    [ObservableProperty] string sizeLine = "";
    /// <summary>Why it stopped — the card shows it with Retry instead of the row vanishing.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasError))] string? error;
    public bool HasError => Error is not null;
    [ObservableProperty] string etaLine = "";
    [ObservableProperty] string swarmLine = "";
    [ObservableProperty] double overall;
    [ObservableProperty] bool paused;
    [ObservableProperty] bool starting = true;
    [ObservableProperty] bool seeding;
    [ObservableProperty] bool queueOpen = true;
    [ObservableProperty] bool hasQueue;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Fastest))] bool inOrder;

    /// <summary>The order chips: picking one switches; picking the one already on keeps it on.</summary>
    public bool Fastest
    {
        get => !InOrder;
        set { if (value) _ = Downloads.Instance.SetOrder(this, false); else OnPropertyChanged(); }
    }

    public bool OrderedChip
    {
        get => InOrder;
        set { if (value) _ = Downloads.Instance.SetOrder(this, true); else OnPropertyChanged(); }
    }

    partial void OnInOrderChanged(bool value) => OnPropertyChanged(nameof(OrderedChip));

    public string? Poster => Job.Poster;
}

/// <summary>
/// The download manager — what useDownloads.ts is on the phone, on top of
/// MonoTorrent. Jobs persist across launches, run side by side, can be paused,
/// and files can be skipped or put back mid-download.
/// </summary>
public sealed class Downloads
{
    public static Downloads Instance { get; } = new();

    const string Key = "torrent-active-download";

    public ObservableCollection<ActiveDownload> Live { get; } = new();

    /// <summary>Human-readable failures, for the shell to show.</summary>
    public event Action<string>? Failed;

    readonly DispatcherTimer tick;

    Downloads()
    {
        tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        tick.Tick += async (_, _) => await Tick();
        tick.Start();
    }

    static List<DownloadJob> ReadQueue() => Store.Load(Key, new List<DownloadJob>()).Where(j => j.Uri.Length > 0).ToList();

    static void WriteQueue(IEnumerable<DownloadJob> jobs)
    {
        var list = jobs.ToList();
        if (list.Count == 0) Store.Remove(Key);
        else Store.Save(Key, list);
    }

    void Persist() => WriteQueue(Live.SelectMany(l => l.Waiting.Prepend(l.Job with
    {
        FileIndices = l.Wanted.Count > 0 || l.Meta is not null ? l.Wanted.ToList() : l.Job.FileIndices,
        SavedIndices = l.SavedSet.ToList(),
        Paused = l.Paused,
        InOrder = l.InOrder,
    })));

    /// <summary>Pick up whatever was running when the app last closed.</summary>
    public void Restore()
    {
        foreach (var job in ReadQueue()) Start(job, persist: false);
        // One joining another writes the list down, short of those not started yet.
        Persist();
    }

    static string HashKey(string uri) => TitleText.HashOf(uri) ?? uri;

    public bool IsLive(string uri) => Live.Any(l => HashKey(l.Job.Uri) == HashKey(uri));

    public void Start(DownloadJob job, bool persist = true)
    {
        var settings = AppSettings.Load();
        var uri = settings.AddTrackers ? TitleText.WithTrackers(job.Uri) : job.Uri;
        if (Live.FirstOrDefault(l => HashKey(l.Job.Uri) == HashKey(uri)) is { } running)
        {
            _ = Widen(running, job);
            return;
        }
        var row = new ActiveDownload(job with { Uri = uri }) { Paused = job.Paused };
        Live.Add(row);
        if (persist) Persist();
        _ = Begin(row, settings);
    }

    async Task Begin(ActiveDownload row, AppSettings settings)
    {
        try
        {
            var (torrent, meta) = await TorrentEngine.Instance.Inspect(row.Job.Uri, TimeSpan.FromSeconds(90));
            if (!Live.Contains(row)) return;
            row.Meta = meta;

            var job = row.Job;
            var indices = job.FileIndices.Where(i => i >= 0 && i < meta.Files.Count).ToList();
            if (job.All && indices.Count == 0)
            {
                indices = meta.Files.Select(f => f.Index).ToList();
            }
            else if (job.Season is not null)
            {
                var season = Pick.SeasonFiles(meta.Files, job.Season);
                if (season.Count > 0) indices = season;
            }
            else if (indices.Count == 0 && job.Auto is not null)
            {
                if (Pick.PickFile(meta.Files, job.Auto == "best" ? null : job.Auto) is int picked) indices = new() { picked };
            }
            if (indices.Count == 0 && Pick.PickFile(meta.Files) is int fallback) indices = new() { fallback };

            // Programs, scripts and shortcuts never reach the disk, however the download was started.
            var unsafeFiles = indices.Where(i => Pick.IsUnsafe(meta.Files[i].Path)).ToList();
            if (unsafeFiles.Count > 0)
            {
                indices = indices.Except(unsafeFiles).ToList();
                var names = string.Join(", ", unsafeFiles.Take(3).Select(i => meta.Files[i].Name));
                Log.Warn("download", $"'{meta.Name}': skipped {unsafeFiles.Count} runnable/unsafe file(s): {string.Join(", ", unsafeFiles.Select(i => meta.Files[i].Path))}");
                Failed?.Invoke($"Skipped {unsafeFiles.Count} file{(unsafeFiles.Count == 1 ? "" : "s")} that aren't video, audio, subtitles or images ({names}{(unsafeFiles.Count > 3 ? "…" : "")}) — programs, archives and disk images are how malware spreads.");
            }
            // Programs elsewhere in the release than what was picked: never downloaded, but they mark a fake one.
            else if (Pick.RunnableWarning(Pick.Runnable(meta.Files)) is { } warning)
            {
                Log.Warn("download", $"'{meta.Name}': release holds runnable file(s), not downloaded: {string.Join(", ", Pick.Runnable(meta.Files))}");
                Failed?.Invoke(warning);
            }
            if (indices.Count == 0) throw new InvalidOperationException(unsafeFiles.Count > 0 ? "This torrent holds no videos — only programs, archives or other files that aren't downloaded." : "No video in this torrent");

            var queue = job.QueueIndices is { Count: > 0 } q ? q.Where(i => i < meta.Files.Count && !Pick.IsUnsafe(meta.Files[i].Path)).ToList() : indices;
            // Settled now: asked again by season or tag after a restart, it brought back the episodes skipped here.
            row.Job = job with { FileIndices = indices, QueueIndices = queue, Season = null, Auto = null };
            row.Wanted.Clear();
            foreach (var i in indices) row.Wanted.Add(i);
            if (string.IsNullOrEmpty(job.TitleName))
            {
                var cleaned = TitleText.SearchableName(job.Title ?? meta.Name);
                row.Headline = cleaned.Length > 0 ? cleaned : meta.Name;
            }

            row.Queue.Clear();
            var ordered = queue.Select(i => meta.Files[i]).ToList();
            ordered.Sort(Pick.FileOrder);
            foreach (var f in ordered) row.Queue.Add(new QueueFile { Index = f.Index, Name = f.Name, Size = f.Size });
            row.HasQueue = row.Queue.Count > 1;

            var folder = job.All
                ? meta.Name
                : job.TitleName ?? (TitleText.SearchableName(job.Title ?? meta.Name) is { Length: > 0 } s ? s : meta.Name);
            row.SaveDir = Path.Combine(settings.DownloadDir, Paths.Safe(folder));

            if (StreamSession.Current is { } watching && watching.Manager.Torrent?.InfoHashes.V1OrV2.ToHex() == torrent.InfoHashes.V1OrV2.ToHex())
                (watching.Held, watching.Borrowed) = (row.Paused, true);

            var hex = torrent.InfoHashes.V1OrV2.ToHex().ToLowerInvariant();
            var cache = Path.Combine(Paths.StreamCache, hex);
            var manager = await TorrentEngine.Instance.Manager(torrent, job.InCache == hex && Directory.Exists(cache) ? cache : row.SaveDir, row.Job.Uri);
            row.Manager = manager;
            row.Job = row.Job with { InCache = TorrentEngine.SamePath(manager.SavePath, cache) ? hex : null };
            if (row.Job.InCache is not null) StartKits.Forget(hex);
            for (var i = 0; i < manager.Files.Count; i++)
            {
                var watched = StreamSession.Current?.Manager == manager && StreamSession.Current.FileIndex == i;
                var wanted = (row.Wanted.Contains(i) || watched) && !Pick.IsUnsafe(meta.Files[i].Path);
                await manager.SetFilePriorityAsync(manager.Files[i], wanted ? Priority.Normal : Priority.DoNotDownload);
            }
            await ApplyOrder(row);
            if (!row.Paused && manager.State is TorrentState.Stopped or TorrentState.Paused or TorrentState.Error)
                await manager.StartAsync();
            while (row.Waiting.Count > 0 && Live.Contains(row))
            {
                var more = row.Waiting[0];
                row.Waiting.RemoveAt(0);
                await Widen(row, more);
            }
            Persist();
            Update(row);
        }
        catch (Exception e)
        {
            if (!Live.Contains(row)) return;
            Log.Error("download", $"'{row.Headline}' failed", e);
            row.Error = e is UnauthorizedAccessException or IOException
                ? $"Can't write to {(row.SaveDir.Length > 0 ? row.SaveDir : settings.DownloadDir)} — {e.Message} Change the download folder and retry."
                : e.GetBaseException().Message;
            row.Starting = false;
            row.Stage = "Couldn't start";
            Persist();
        }
    }

    /// <summary>
    /// The phone's add(): another episode or season out of a torrent already downloading widens
    /// that download rather than being dropped — and one skipped earlier is wanted after all.
    /// </summary>
    async Task Widen(ActiveDownload row, DownloadJob job)
    {
        if (row.Meta is not { } meta || row.Manager is null)
        {
            // Still reading the file list, or starting: Begin picks it up once it has.
            row.Waiting.Add(job);
            Persist();
            return;
        }
        var asked = job.FileIndices.Where(i => i >= 0 && i < meta.Files.Count).ToList();
        if (job.All) asked.AddRange(meta.Files.Select(f => f.Index));
        if (job.Season is not null) asked.AddRange(Pick.SeasonFiles(meta.Files, job.Season));
        if (job.Auto is not null && Pick.PickFile(meta.Files, job.Auto == "best" ? null : job.Auto) is int picked) asked.Add(picked);
        var fresh = asked.Distinct().Where(i => !Pick.IsUnsafe(meta.Files[i].Path) && !row.SavedSet.Contains(i)).ToList();
        if (fresh.Count == 0) return;

        // Into the queue the card lists, in episode order, if this file was not in it yet.
        var queue = (row.Job.QueueIndices ?? row.Job.FileIndices).Union(fresh).ToList();
        row.Job = row.Job with { QueueIndices = queue };
        foreach (var i in fresh.Where(i => row.Queue.All(q => q.Index != i)))
        {
            var f = meta.Files[i];
            var item = new QueueFile { Index = f.Index, Name = f.Name, Size = f.Size };
            var at = row.Queue.TakeWhile(q => Pick.FileOrder(meta.Files[q.Index], f) < 0).Count();
            row.Queue.Insert(at, item);
        }
        row.HasQueue = row.Queue.Count > 1;
        foreach (var i in fresh) await Include(row, i);
    }

    /// <summary>Try a failed download again, from scratch — picking up a download folder changed since.</summary>
    public async Task Retry(ActiveDownload row)
    {
        if (row.Manager is { } old)
        {
            row.Manager = null;
            if (StreamSession.Current?.Manager != old) await TorrentEngine.Instance.Remove(old, false);
        }
        row.Error = null;
        row.CopyFailed = false;
        row.Paused = false;
        row.Starting = true;
        row.Stage = "Getting the file list…";
        row.SizeLine = "";
        await Begin(row, AppSettings.Load());
    }

    bool ticking;

    async Task Tick()
    {
        // A copy into the downloads folder can outlast a tick; never run two at once.
        if (ticking) return;
        ticking = true;
        try
        {
            foreach (var row in Live.ToList())
            {
                if (row.Manager is null) continue;
                await Collect(row);
                Update(row);
            }
        }
        finally
        {
            ticking = false;
        }
    }

    /// <summary>Files that finished since the last tick go to the saved list.</summary>
    async Task Collect(ActiveDownload row)
    {
        // Tried again on Retry, not every second: it is the whole film each time.
        if (row.CopyFailed) return;
        var m = row.Manager!;
        var fresh = false;
        foreach (var i in row.Wanted.ToList())
        {
            if (row.SavedSet.Contains(i) || i >= m.Files.Count) continue;
            var file = m.Files[i];
            if (!file.BitField.AllTrue || !File.Exists(file.DownloadCompleteFullPath)) continue;
            row.SavedSet.Add(i);
            fresh = true;
            var info = row.Meta!.Files[i];
            var path = file.DownloadCompleteFullPath;
            // A download that took over the torrent being watched writes into the
            // stream cache; the finished file still belongs in the downloads folder.
            if (!path.StartsWith(row.SaveDir, StringComparison.OrdinalIgnoreCase))
            {
                var target = SavedAt(row, i);
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    await Task.Run(() => File.Copy(path, target, true));
                    path = target;
                }
                catch (Exception e)
                {
                    // Not saved: listed from the stream cache, it was gone at the next launch.
                    row.SavedSet.Remove(i);
                    row.CopyFailed = true;
                    row.Error = $"Could not copy {info.Name} to the downloads folder: {e.Message}";
                    Failed?.Invoke(row.Error);
                    break;
                }
            }
            MarkFromInternet(path);
            if (info.IsVideo || row.Job.All)
            {
                SavedDownloads.Record(new SavedDownload
                {
                    Name = info.Name,
                    Size = info.Size,
                    At = Store.Now,
                    Path = path,
                    Poster = row.Job.Poster,
                    TitleName = row.Job.All ? null : row.Job.TitleName,
                });
            }
        }
        if (fresh)
        {
            Persist();
            await ApplyOrder(row);
        }

        if (row.Wanted.Count == 0 || row.Waiting.Count > 0 || !row.Wanted.All(row.SavedSet.Contains) || row.Seeding) return;
        var skipped = (row.Job.QueueIndices ?? new()).Any(i => !row.Wanted.Contains(i) && !row.SavedSet.Contains(i));
        if (skipped)
        {
            if (!row.Paused) await Pause(row);
            return;
        }
        if (AppSettings.Load().SeedAfterDownload)
        {
            row.Seeding = true;
            return;
        }
        await Finish(row, deleteIncomplete: false);
    }

    void Update(ActiveDownload row)
    {
        var m = row.Manager;
        if (m is null) return;
        var meta = row.Meta!;
        var wantedFiles = row.Wanted.Where(i => i < m.Files.Count).ToList();
        double total = wantedFiles.Sum(i => (double)meta.Files[i].Size);
        double have = wantedFiles.Sum(i => meta.Files[i].Size * (m.Files[i].BitField.PercentComplete / 100.0));
        var progress = TorrentEngine.ProgressOf(m);
        // Paused, but watched: what the player needs still comes in, and the card says so.
        var watched = row.Paused && Watching(row) is not null;
        var paused = row.Paused && !watched;
        var rate = paused ? 0 : progress.Speed;

        row.Overall = total > 0 ? Math.Min(100, have / total * 100) : 0;
        if (m.State == TorrentState.Error) row.Error = m.Error?.Exception?.GetBaseException().Message ?? "Disk or network failure";
        row.Starting = row.Error is null && !row.Paused && (m.State is TorrentState.Metadata or TorrentState.Starting or TorrentState.Hashing || (have <= 0 && rate <= 0));
        row.Stage = row.Error is not null ? "Stopped with an error"
            : paused ? "Paused"
            : watched ? "Watching"
            : row.Seeding ? "Seeding"
            : m.State switch
            {
                TorrentState.Hashing => "Checking…",
                TorrentState.Metadata or TorrentState.Starting => "Starting…",
                TorrentState.Downloading => rate > 0 ? "Downloading" : "Finding peers…",
                TorrentState.Seeding => "Finishing…",
                _ => "Starting…",
            };
        row.SizeLine = total > 0 ? $"{Format.Bytes(have)} of {Format.Bytes(total)}" + (paused ? "" : $" · {Format.Speed(rate)}") : "";
        row.EtaLine = row.Paused || row.Overall >= 100 ? "" : Format.Eta(total - have, rate);
        row.SwarmLine = $"{progress.Seeds} seeds · {progress.Peers} peers · ↑ {Format.Speed(progress.UploadSpeed)}";

        var done = 0;
        foreach (var file in row.Queue)
        {
            if (!row.Wanted.Contains(file.Index)) { file.State = "Off"; file.Percent = 0; continue; }
            var pct = m.Files[file.Index].BitField.PercentComplete;
            file.Percent = pct;
            if (row.SavedSet.Contains(file.Index)) { file.State = "Done"; done++; }
            else file.State = pct > 0 ? "Downloading" : "Queued";
        }
        row.Counts = row.HasQueue ? $"{done} of {row.Wanted.Count}" : "";
    }

    /// <summary>The player, where it plays out of this download's torrent.</summary>
    static StreamSession? Watching(ActiveDownload row) => StreamSession.Current is { } s && s.Manager == row.Manager ? s : null;

    internal bool IsPaused(TorrentManager manager) => Live.Any(r => r.Manager == manager && r.Paused);

    public async Task Pause(ActiveDownload row)
    {
        row.Paused = true;
        // The film on screen plays on; what is only the download's stops.
        if (Watching(row) is { } watching) watching.Held = true;
        else if (row.Manager is not null) try { await row.Manager.PauseAsync(); } catch { }
        Persist();
        Update(row);
    }

    public async Task Resume(ActiveDownload row)
    {
        row.Paused = false;
        if (Watching(row) is { } watching) watching.Held = false;
        else if (row.Manager is not null) try { await row.Manager.StartAsync(); } catch (Exception e) { Failed?.Invoke(e.Message); }
        // The network may have changed while it was paused: the switch asks only for torrents that run.
        if (row.Manager is not null) Inside.AskAgain(row.Manager);
        Persist();
        Update(row);
    }

    /// <summary>Stop and forget. Finished files stay; partial ones are deleted.</summary>
    public Task Stop(ActiveDownload row) => Finish(row, deleteIncomplete: true);

    async Task Finish(ActiveDownload row, bool deleteIncomplete)
    {
        Live.Remove(row);
        Persist();
        var m = row.Manager;
        if (m is null) return;
        var watching = Watching(row);
        // Started from the player, what it has is in the stream cache, and every finished file is in the downloads
        // folder too by now: the cache's go. Looked at on the disk, not taken from the list: never the only copy.
        var copied = row.Job.InCache is not null && !row.CopyFailed && row.SavedSet.Count > 0
            && row.SavedSet.All(i => i < m.Files.Count && new FileInfo(SavedAt(row, i)) is { Exists: true } f && f.Length == m.Files[i].Length);
        // The file being watched is still open in the player; the stream deletes it when done.
        var partials = deleteIncomplete
            ? m.Files.Where((f, i) => !row.SavedSet.Contains(i) && i != watching?.FileIndex).Select(f => f.DownloadIncompleteFullPath).ToList()
            : new List<string>();
        if (watching is null)
        {
            await TorrentEngine.Instance.Remove(m, copied);
        }
        else
        {
            // Nobody else would ever remove this torrent: the download skips it because it is
            // being watched, and the stream skips it because it was borrowed. Hand it back, with
            // only the watched file (and subtitles) still wanted.
            for (var i = 0; i < m.Files.Count; i++)
                if (i != watching.FileIndex && !watching.Meta.Files[i].IsSubtitle)
                    try { await m.SetFilePriorityAsync(m.Files[i], Priority.DoNotDownload); } catch { }
            var saved = row.SavedSet.Contains(watching.FileIndex);
            watching.TakeBack(deleteIncomplete && !saved, copied && saved);
        }
        foreach (var path in partials)
        {
            try { File.Delete(path); } catch { }
        }
        TidyEmpty(row.SaveDir);
    }

    static void TidyEmpty(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return;
            foreach (var sub in Directory.GetDirectories(dir)) TidyEmpty(sub);
            if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
        }
        catch { }
    }

    /// <summary>Fastest (every file at once) or In order (the next file first) for one download.</summary>
    public async Task SetOrder(ActiveDownload row, bool inOrder)
    {
        if (row.InOrder == inOrder) return;
        row.InOrder = inOrder;
        Persist();
        await ApplyOrder(row);
    }

    /// <summary>
    /// In order: the first file still to come at Highest, the one after at High, so they finish
    /// one after another — MonoTorrent picks by file priority first. Fastest: all alike.
    /// The file being watched keeps whatever the stream gave it.
    /// </summary>
    static async Task ApplyOrder(ActiveDownload row)
    {
        if (row.Manager is not { } m) return;
        var pending = row.Queue.Select(q => q.Index)
            .Where(i => row.Wanted.Contains(i) && !row.SavedSet.Contains(i) && i < m.Files.Count)
            .Where(i => !(StreamSession.Current?.Manager == m && StreamSession.Current.FileIndex == i))
            .ToList();
        for (var r = 0; r < pending.Count; r++)
        {
            var priority = !row.InOrder ? Priority.Normal : r == 0 ? Priority.Highest : r == 1 ? Priority.High : Priority.Normal;
            var file = m.Files[pending[r]];
            if (file.Priority != priority) try { await m.SetFilePriorityAsync(file, priority); } catch { }
        }
    }

    public async Task Skip(ActiveDownload row, int index)
    {
        row.Wanted.Remove(index);
        if (row.Manager is not null) await row.Manager.SetFilePriorityAsync(row.Manager.Files[index], Priority.DoNotDownload);
        await ApplyOrder(row);
        Persist();
        Update(row);
    }

    /// <summary>
    /// Tag a finished file as downloaded from the internet (the Mark of the Web a browser
    /// adds), so Windows SmartScreen and Office warn before anything in it is opened or run.
    /// </summary>
    static void MarkFromInternet(string path)
    {
        // Anywhere else the mark is a file of its own beside the film, by that odd name.
        if (!OperatingSystem.IsWindows()) return;
        try { File.WriteAllText(path + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n"); } catch { }
    }

    public async Task Include(ActiveDownload row, int index)
    {
        if (row.Meta is { } meta && index < meta.Files.Count && Pick.IsUnsafe(meta.Files[index].Path)) return;
        row.Wanted.Add(index);
        row.Seeding = false;
        if (row.Manager is not null)
        {
            await row.Manager.SetFilePriorityAsync(row.Manager.Files[index], Priority.Normal);
            await ApplyOrder(row);
            if (row.Paused) await Resume(row);
        }
        Persist();
        Update(row);
    }

    /// <summary>Where a finished file is in the downloads folder.</summary>
    static string SavedAt(ActiveDownload row, int index) => Path.Combine(row.SaveDir, row.Meta!.Files[index].Path.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>The finished file for a queue row, for playing straight off disk.</summary>
    public static string? FilePath(ActiveDownload row, int index)
    {
        if (row.Manager is null || row.Meta is null || !row.SavedSet.Contains(index)) return null;
        var copied = SavedAt(row, index);
        return File.Exists(copied) ? copied : row.Manager.Files[index].DownloadCompleteFullPath;
    }

    public async Task StopAll()
    {
        tick.Stop();
        foreach (var row in Live.Where(r => r.Manager is not null))
        {
            try { await row.Manager!.StopAsync(TimeSpan.FromSeconds(2)); } catch { }
        }
    }
}
