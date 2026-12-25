using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;

using Kyberware.Control.Workers;
using Kyberware.Edge.Clients;
using Kyberware.Edge.Configuration;
using Kyberware.Edge.Telemetry;
using Kyberware.UnitTests.Edge;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>
/// The control plane replaces, without a human, a file that every edge node reads. These tests pin what it
/// accepts from the source, and that a refresh which fails changes nothing.
/// </summary>
[Collection(EdgeGeoIpMetrics.Name)]
public sealed class GeoIpDatabaseUpdaterTests : IDisposable
{
    private const string DownloadUrl = "https://download.example.com/geoip/databases/GeoLite2-Country/download?suffix=tar.gz";
    private const string ChecksumUrl = DownloadUrl + ".sha256";
    private const string StorageUrl = "https://storage.example.net/GeoLite2-Country.tar.gz?signature=secret";

    private static readonly DateTimeOffset Now = new(2026, 12, 25, 3, 0, 0, TimeSpan.Zero);
    private static readonly byte[] Database =
        TestGeoIpDatabase.Build("GeoLite2-Country", Now.AddDays(-3), ("203.0.113.0/24", "SK", null));

    private readonly string _directory = Directory.CreateTempSubdirectory("kyberware-geoip-").FullName;
    private readonly FakeSource _source = new();

    private string DatabasePath => Path.Combine(_directory, "geoip.mmdb");

    private string SourceFile => DatabasePath + GeoIpDatabaseUpdater.SourceSuffix;

    public void Dispose()
    {
        _source.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task AMaxMindDownload_IsInstalled_AndTheEdgeNodeReadsIt()
    {
        byte[] archive = MaxMindArchive(Database);
        _source.Answer(ChecksumUrl, Ok(Encoding.ASCII.GetBytes(Sha256(archive) + "  GeoLite2-Country_20261222.tar.gz\n")));
        _source.Answer(DownloadUrl, Redirect(StorageUrl));
        _source.Answer(StorageUrl, Ok(archive));

        GeoIpUpdateResult result = await UpdateAsync(Options());

        Assert.True(result.Installed);
        Assert.Equal(archive.Length, result.Bytes);
        Assert.Equal([DatabasePath, SourceFile], Directory.GetFileSystemEntries(_directory).Order(StringComparer.Ordinal));

        using EdgeMetrics metrics = new(meterFactory: null, new DomainVerificationFailureRegistry());
        using MaxMindGeoIpResolver edge = new(
            Microsoft.Extensions.Options.Options.Create(new GeoIpOptions { Path = DatabasePath }),
            metrics,
            TimeProvider.System,
            NullLogger<MaxMindGeoIpResolver>.Instance);
        Assert.Equal("SK", edge.Resolve(IPAddress.Parse("203.0.113.9"))?.Country);
    }

    [Theory]
    [InlineData(StorageUrl)]
    [InlineData("http://download.example.com/files/geoip.tar.gz")] // the same host, but everybody on the way can read it
    [InlineData("https://download.example.com:8443/files/geoip.tar.gz")] // the same host, but another server
    public async Task TheLicenceKey_GoesToTheNamedServerOnly(string target)
    {
        byte[] archive = MaxMindArchive(Database);
        _source.Answer(ChecksumUrl, Ok(Encoding.ASCII.GetBytes(Sha256(archive))));
        _source.Answer(DownloadUrl, Redirect(target));
        _source.Answer(target, Ok(archive));
        GeoIpUpdateWorkerOptions options = Options();
        options.AllowPrivateSource = true; // this also permits the redirect to http

        _ = await UpdateAsync(options);

        string credential = "Basic " + Convert.ToBase64String("123456:licence"u8);
        Assert.Equal(
            [(ChecksumUrl, credential), (DownloadUrl, credential), (target, null)],
            _source.Requests);
    }

    [Theory]
    [InlineData(5, true)]
    [InlineData(6, false)]
    public async Task ASource_MayRedirectFiveTimes(int redirects, bool installed)
    {
        string[] urls = [DownloadUrl, .. Enumerable.Range(1, redirects).Select(static hop => $"https://hop{hop}.example.net/geoip.mmdb")];

        for (int hop = 0; hop < redirects; hop++)
        {
            _source.Answer(urls[hop], Redirect(urls[hop + 1]));
        }

        _source.Answer(urls[redirects], Ok(Database));

        Exception? failure = await Record.ExceptionAsync(() => UpdateAsync(Options(checksumUrl: null)));

        Assert.Equal(installed, failure is null);
        Assert.Equal(installed, File.Exists(DatabasePath));
        Assert.Equal(urls.Take(6), _source.Requests.Select(static request => request.Url));
    }

    [Fact]
    public async Task ARedirectWithoutAHost_StaysOnTheSameServer()
    {
        // On Linux, the path alone also parses as the URL of a local file.
        const string Target = "https://download.example.com/files/geoip.mmdb";
        _source.Answer(DownloadUrl, Redirect("/files/geoip.mmdb"));
        _source.Answer(Target, Ok(Database));

        Assert.True((await UpdateAsync(Options(checksumUrl: null))).Installed);
        Assert.Equal([DownloadUrl, Target], _source.Requests.Select(static request => request.Url));
        Assert.All(_source.Requests, static request => Assert.StartsWith("Basic ", request.Authorization, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("geoip.mmdb")]
    [InlineData("geoip.mmdb.gz")]
    [InlineData("geoip.tar.gz")]
    [InlineData("geoip.tar")]
    public async Task EachFormat_YieldsTheDatabaseInsideIt(string format)
    {
        byte[] content = format switch
        {
            "geoip.mmdb" => Database,
            "geoip.mmdb.gz" => Gzip(Database),
            "geoip.tar.gz" => MaxMindArchive(Database),
            _ => Tar(("db/geoip.mmdb", Database)),
        };
        _source.Answer(DownloadUrl, Ok(content));

        GeoIpUpdateResult result = await UpdateAsync(Options(checksumUrl: null));

        Assert.True(result.Installed);
        Assert.Equal(Database, await File.ReadAllBytesAsync(DatabasePath, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("a checksum of another file", "The SHA-256 of the GeoIP download is not the one in the checksum file")]
    [InlineData("a checksum file with other text", "The GeoIP checksum file does not start with a SHA-256 value")]
    [InlineData("a checksum file that is missing", "download.example.com answered 404")]
    [InlineData("a wrong licence key", "download.example.com answered 401")]
    [InlineData("an HTML page", "is not a MaxMind database")]
    [InlineData("an ASN edition", "is not a City or a Country edition")]
    [InlineData("half an archive", "is not a MaxMind database")]
    [InlineData("a damaged archive", "The GeoIP download cannot be unpacked")]
    [InlineData("an archive without a database", "contains no .mmdb file")]
    [InlineData("a declared size above the limit", "more than the permitted 1024 bytes")]
    [InlineData("a real size above the limit", "more than the permitted 1024 bytes")]
    [InlineData("a content above the limit", "more than the permitted 65536 bytes")]
    [InlineData("a sparse file above the limit", "more than the permitted 65536 bytes")]
    [InlineData("a redirect to http", "redirects to an address that is not a permitted https URL")]
    [InlineData("a redirect to a file", "redirects to an address that is not a permitted https URL")]
    [InlineData("a redirect loop", "redirects without an end")]
    [InlineData("a redirect to nowhere", "download.example.com answered 302")]
    public async Task ASourceThatCannotBeUsed_ChangesNothing(string source, string reason)
    {
        byte[] archive = MaxMindArchive(Database);
        byte[] old = await InstallOldDatabaseAsync(age: TimeSpan.FromDays(8));
        GeoIpUpdateWorkerOptions options = Options(
            source.StartsWith("a checksum", StringComparison.Ordinal) ? ChecksumUrl : null);

        _source.Answer(ChecksumUrl, source switch
        {
            "a checksum of another file" => Ok(Encoding.ASCII.GetBytes(Sha256(Database))),
            "a checksum file with other text" => Ok(Encoding.ASCII.GetBytes("<html>" + new string(' ', 8192) + "</html>")),
            _ => Status(HttpStatusCode.NotFound),
        });
        _source.Answer(DownloadUrl, source switch
        {
            "a wrong licence key" => Status(HttpStatusCode.Unauthorized),
            "an HTML page" => Ok("<html><body>Rate limited</body></html>"u8.ToArray()),
            "an ASN edition" => Ok(TestGeoIpDatabase.Build("GeoLite2-ASN", Now, ("203.0.113.0/24", "SK", null))),
            "half an archive" => Ok(archive[..(archive.Length / 2)]),
            "a damaged archive" => Ok([.. archive[..32], .. new byte[archive.Length - 32]]),
            "an archive without a database" => Ok(Gzip(Tar(("readme/README.txt", "nothing here"u8.ToArray())))),
            // Refused before the body, which would never end.
            "a declared size above the limit" => Body(static () => new SilentStream(), declaredLength: 4096),
            "a real size above the limit" => Body(static () => new UnsizedStream(new byte[4096])),
            "a content above the limit" => Ok(Gzip([.. new byte[1 << 20], .. Database])),
            "a sparse file above the limit" => Ok(Gzip(SparseTar(realSize: 1 << 20))),
            "a redirect to http" => Redirect("http://storage.example.net/geoip.mmdb"),
            "a redirect to a file" => Redirect("file:///etc/passwd"),
            "a redirect loop" => Redirect(DownloadUrl),
            "a redirect to nowhere" => Status(HttpStatusCode.Found),
            _ => Ok(archive),
        });
        options.TimeoutSeconds = 5;
        options.MaxDownloadBytes = source switch
        {
            "a declared size above the limit" or "a real size above the limit" => 1024,
            "a content above the limit" or "a sparse file above the limit" => 64 * 1024,
            _ => 1 << 20,
        };

        InvalidOperationException failure =
            await Assert.ThrowsAsync<InvalidOperationException>(() => UpdateAsync(options));

        Assert.Contains(reason, failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("?", failure.Message, StringComparison.Ordinal);
        Assert.Equal(old, await File.ReadAllBytesAsync(DatabasePath, TestContext.Current.CancellationToken));
        Assert.Equal([DatabasePath, SourceFile], Directory.GetFileSystemEntries(_directory).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task ASourceThatStopsInTheMiddle_EndsAtTheLimit()
    {
        // The headers arrive at once, and HttpClient.Timeout counts only until then.
        byte[] old = await InstallOldDatabaseAsync(age: TimeSpan.FromDays(8));
        _source.Answer(DownloadUrl, Body(static () => new SilentStream()));
        GeoIpUpdateWorkerOptions options = Options(checksumUrl: null);
        options.TimeoutSeconds = 1;

        await Assert.ThrowsAsync<TimeoutException>(() => UpdateAsync(options));

        Assert.Equal(old, await File.ReadAllBytesAsync(DatabasePath, TestContext.Current.CancellationToken));
        Assert.Equal([DatabasePath, SourceFile], Directory.GetFileSystemEntries(_directory).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task TheLimit_AlsoEndsTheWorkAfterTheDownload()
    {
        // The time is over with the last byte of the download, so before the file is unpacked and installed.
        ExpiringClock clock = new();
        _source.Answer(DownloadUrl, Body(() => new UnsizedStream(MaxMindArchive(Database), atTheEnd: clock.Expire)));

        await Assert.ThrowsAsync<TimeoutException>(() => new GeoIpDatabaseUpdater(_source, clock).UpdateAsync(
            Options(checksumUrl: null), TestContext.Current.CancellationToken));

        Assert.Empty(Directory.GetFileSystemEntries(_directory));
    }

    [Fact]
    public async Task AStopOfTheProcess_IsNotReportedAsATimeout()
    {
        using CancellationTokenSource stopping = new();
        _source.Answer(DownloadUrl, () =>
        {
            stopping.Cancel();
            return Body(static () => new SilentStream())();
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Create().UpdateAsync(Options(checksumUrl: null), stopping.Token));

        Assert.Empty(Directory.GetFileSystemEntries(_directory));
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, false)]
    [InlineData(6, false)]
    [InlineData(8, true)]
    public async Task OnlyADatabaseThatIsDue_IsDownloaded(int ageInDays, bool downloaded)
    {
        // Thus a restart costs no download: MaxMind permits 30 of them in a day.
        _ = await InstallOldDatabaseAsync(TimeSpan.FromDays(ageInDays));
        _source.Answer(DownloadUrl, Ok(Database));

        GeoIpUpdateResult result = await UpdateAsync(Options(checksumUrl: null));

        Assert.Equal(downloaded, result.Installed);
        Assert.Equal(downloaded ? 1 : 0, _source.Requests.Count);
    }

    [Theory]
    [InlineData(60)]
    [InlineData(6 * 60)]
    [InlineData(500)]
    [InlineData(24 * 60)]
    [InlineData(7 * 24 * 60)]
    public async Task TheDatabase_IsDownloadedAgainAtTheInterval(int intervalMinutes)
    {
        // The passes of the worker come at fixed times, and each download takes some seconds. So the file is always a
        // little younger than the time since the pass that installed it.
        TimeSpan interval = TimeSpan.FromMinutes(intervalMinutes);
        ControlTestClock clock = new(Now);
        _source.Answer(DownloadUrl, () =>
        {
            clock.Now += TimeSpan.FromSeconds(20);
            return Ok(Database)();
        });
        GeoIpDatabaseUpdater updater = new(_source, clock);
        GeoIpUpdateWorkerOptions options = Options(checksumUrl: null);
        options.IntervalMinutes = intervalMinutes;
        List<DateTimeOffset> downloads = [];

        for (DateTimeOffset pass = Now; pass <= Now + (3 * interval); pass += options.PassInterval)
        {
            clock.Now = pass;

            if ((await updater.UpdateAsync(options, TestContext.Current.CancellationToken)).Installed)
            {
                File.SetLastWriteTimeUtc(DatabasePath, clock.Now.UtcDateTime);
                downloads.Add(pass);
            }
        }

        Assert.Equal([Now, Now + interval, Now + (2 * interval), Now + (3 * interval)], downloads);
    }

    [Fact]
    public async Task AChangedUrl_IsUsedAtOnce_AndNotAfterTheInterval()
    {
        // From the Country to the City edition: the installed file is young, but it is not what is configured.
        const string CityUrl = "https://download.example.com/geoip/databases/GeoLite2-City/download?suffix=tar.gz";
        _ = await InstallOldDatabaseAsync(age: TimeSpan.FromDays(1));
        _source.Answer(CityUrl, Ok(Database));
        GeoIpUpdateWorkerOptions options = Options(checksumUrl: null);
        options.DownloadUrl = CityUrl;

        Assert.True((await UpdateAsync(options)).Installed);

        File.SetLastWriteTimeUtc(DatabasePath, Now.UtcDateTime);
        Assert.False((await UpdateAsync(options)).Installed);
        Assert.Equal(Database, await File.ReadAllBytesAsync(DatabasePath, TestContext.Current.CancellationToken));
        Assert.DoesNotContain("City", await File.ReadAllTextAsync(SourceFile, TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFileThatTheOperatorPutThere_IsReplacedAtTheFirstPass()
    {
        _ = await InstallOldDatabaseAsync(age: TimeSpan.FromDays(1));
        File.Delete(SourceFile);
        _source.Answer(DownloadUrl, Ok(Database));

        Assert.True((await UpdateAsync(Options(checksumUrl: null))).Installed);
    }

    [Fact]
    public async Task TheRemainsOfAStoppedProcess_AreRemoved()
    {
        string old = Directory.CreateDirectory(Path.Combine(_directory, ".geoip-old")).FullName;
        string current = Directory.CreateDirectory(Path.Combine(_directory, ".geoip-current")).FullName;
        await File.WriteAllTextAsync(Path.Combine(old, "download"), "half", TestContext.Current.CancellationToken);
        Directory.SetLastWriteTimeUtc(old, Now.UtcDateTime.AddHours(-3));
        Directory.SetLastWriteTimeUtc(current, Now.UtcDateTime.AddMinutes(-3));
        _source.Answer(DownloadUrl, Ok(Database));

        _ = await UpdateAsync(Options(checksumUrl: null));

        Assert.False(Directory.Exists(old));
        Assert.True(Directory.Exists(current), "it can belong to a refresh that still runs");
    }

    [Fact]
    public async Task ADirectoryThatCannotBeWritten_IsNamedInTheError()
    {
        string file = Path.Combine(_directory, "a-file");
        await File.WriteAllTextAsync(file, string.Empty, TestContext.Current.CancellationToken);
        GeoIpUpdateWorkerOptions options = Options(checksumUrl: null);
        options.DatabasePath = Path.Combine(file, "geoip.mmdb");

        InvalidOperationException failure =
            await Assert.ThrowsAsync<InvalidOperationException>(() => UpdateAsync(options));

        Assert.Contains("cannot write to " + file, failure.Message, StringComparison.Ordinal);
        Assert.Empty(_source.Requests);
    }

    [Theory]
    [InlineData("0123456789abcdef0123456789ABCDEF0123456789abcdef0123456789abcdef", true)]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef  a.tar.gz\n", true)]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcde", false)]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdeg", false)]
    [InlineData("", false)]
    public void ParseChecksum_AcceptsOnlyASha256AtTheStart(string text, bool accepted) =>
        Assert.Equal(accepted, GeoIpDatabaseUpdater.ParseChecksum(text) is { Length: 32 });

    private GeoIpDatabaseUpdater Create() => new(_source, new ControlTestClock(Now));

    private Task<GeoIpUpdateResult> UpdateAsync(GeoIpUpdateWorkerOptions options) =>
        Create().UpdateAsync(options, TestContext.Current.CancellationToken);

    private GeoIpUpdateWorkerOptions Options(string? checksumUrl = ChecksumUrl) => new()
    {
        Enabled = true,
        DownloadUrl = DownloadUrl,
        ChecksumUrl = checksumUrl,
        AccountId = "123456",
        LicenseKey = "licence",
        DatabasePath = DatabasePath,
    };

    private async Task<byte[]> InstallOldDatabaseAsync(TimeSpan age)
    {
        byte[] old = TestGeoIpDatabase.Build("GeoLite2-Country", Now.AddDays(-30), ("203.0.113.0/24", "CZ", null));
        await File.WriteAllBytesAsync(DatabasePath, old, TestContext.Current.CancellationToken);
        File.SetLastWriteTimeUtc(DatabasePath, (Now - age).UtcDateTime);
        await File.WriteAllTextAsync(
            SourceFile,
            GeoIpDatabaseUpdater.SourceOf(DownloadUrl),
            TestContext.Current.CancellationToken);

        return old;
    }

    private static Func<HttpResponseMessage> Ok(byte[] content) =>
        () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) };

    private static Func<HttpResponseMessage> Status(HttpStatusCode status) => () => new HttpResponseMessage(status);

    private static Func<HttpResponseMessage> Body(Func<Stream> content, long? declaredLength = null) => () =>
    {
        HttpResponseMessage response = new(HttpStatusCode.OK) { Content = new StreamContent(content()) };
        response.Content.Headers.ContentLength = declaredLength;
        return response;
    };

    private static Func<HttpResponseMessage> Redirect(string location) => () =>
    {
        HttpResponseMessage response = new(HttpStatusCode.Found);
        response.Headers.Location = new Uri(location, UriKind.RelativeOrAbsolute);
        return response;
    };

    private static string Sha256(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    private static byte[] MaxMindArchive(byte[] database) => Gzip(Tar(
        ("GeoLite2-Country_20261222/COPYRIGHT.txt", "text"u8.ToArray()),
        ("GeoLite2-Country_20261222/GeoLite2-Country.mmdb", database)));

    private static byte[] Gzip(byte[] content)
    {
        using MemoryStream buffer = new();

        using (GZipStream gzip = new(buffer, CompressionLevel.Fastest, leaveOpen: true))
        {
            gzip.Write(content);
        }

        return buffer.ToArray();
    }

    private static byte[] Tar(params (string Name, byte[] Content)[] entries)
    {
        using MemoryStream buffer = new();

        using (TarWriter tar = new(buffer, TarEntryFormat.Pax, leaveOpen: true))
        {
            foreach ((string name, byte[] content) in entries)
            {
                tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(content) });
            }
        }

        return buffer.ToArray();
    }

    /// <summary>An archive of 2 KB whose only file is one hole, which the reader fills with zero bytes.</summary>
    private static byte[] SparseTar(int realSize)
    {
        using MemoryStream buffer = new();
        byte[] map = new byte[512];
        _ = Encoding.ASCII.GetBytes(FormattableString.Invariant($"1\n{realSize}\n0\n"), map);
        Dictionary<string, string> attributes = new(StringComparer.Ordinal)
        {
            ["GNU.sparse.major"] = "1",
            ["GNU.sparse.minor"] = "0",
            ["GNU.sparse.name"] = "geoip.mmdb",
            ["GNU.sparse.realsize"] = FormattableString.Invariant($"{realSize}"),
        };

        using (TarWriter tar = new(buffer, TarEntryFormat.Pax, leaveOpen: true))
        {
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "geoip.mmdb", attributes) { DataStream = new MemoryStream(map) });
        }

        return buffer.ToArray();
    }

    /// <summary>The provider: it answers each URL as the test says and keeps every request.</summary>
    private sealed class FakeSource : HttpMessageHandler, IHttpClientFactory
    {
        private readonly Dictionary<string, Func<HttpResponseMessage>> _answers = new(StringComparer.Ordinal);

        internal List<(string Url, string? Authorization)> Requests { get; } = [];

        internal void Answer(string url, Func<HttpResponseMessage> answer) => _answers[url] = answer;

        public HttpClient CreateClient(string name)
        {
            Assert.Equal(GeoIpDatabaseUpdater.HttpClientName, name);
            return new HttpClient(this, disposeHandler: false);
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            string url = request.RequestUri!.AbsoluteUri;
            Requests.Add((url, request.Headers.Authorization?.ToString()));

            return Task.FromResult(_answers[url]());
        }
    }

    /// <summary>A body whose length is not known in advance.</summary>
    private sealed class UnsizedStream(byte[] content, Action? atTheEnd = null) : MemoryStream(content)
    {
        public override bool CanSeek => false;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int read = await base.ReadAsync(buffer, cancellationToken);

            if (read == 0)
            {
                atTheEnd?.Invoke();
            }

            return read;
        }
    }

    /// <summary>A clock whose timers end when the test says so, and not before.</summary>
    private sealed class ExpiringClock : TimeProvider
    {
        private readonly List<Action> _timers = [];

        public override DateTimeOffset GetUtcNow() => Now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _timers.Add(() => callback(state));
            return new Timer();
        }

        internal void Expire() => _timers.ForEach(static timer => timer());

        private sealed class Timer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose()
            {
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    /// <summary>A body that never sends a byte and never ends.</summary>
    private sealed class SilentStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
