using System.Net;
using System.Text;
using System.Text.Json.Nodes;

using Kyberware.Cli.Commands.Links.Tools;
using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Links.Tools;

public sealed class LinkQrCommandTests
{
    private static readonly byte[] SvgImage = Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\"/>");

    [Fact]
    public async Task An_svg_is_fetched_from_the_qr_url_without_any_credential_and_saved()
    {
        using CliHarness cli = new();
        await ToolTestSupport.SignInWithLinkAsync(cli);
        AnswerImage(cli, SvgImage, "image/svg+xml");
        string path = Path.Combine(cli.ScratchPath, "qr-code");

        int exit = await cli.RunAsync("links", "qr", LinkFixtures.LinkId, "-o", path);

        Assert.Equal(ExitCodes.Success, exit);
        CapturedRequest qr = Assert.Single(cli.Requests, request => request.Uri.AbsolutePath == ToolTestSupport.QrPath);
        Assert.Equal("https://go.example.com/autumn/qr?format=svg", qr.Uri.AbsoluteUri);
        Assert.False(qr.Headers.ContainsKey("Authorization"));
        Assert.False(qr.Headers.ContainsKey("X-Api-Key"));
        Assert.Equal("image/svg+xml", qr.Headers["Accept"]);
        Assert.All(
            cli.Requests.Where(request => request.Uri.AbsolutePath != ToolTestSupport.QrPath),
            request => Assert.True(
                request.Headers.TryGetValue("Authorization", out string? value)
                    && string.Equals(value, "Bearer " + CliHarness.ApiKey, StringComparison.Ordinal),
                "An API request did not carry the key as a bearer token."));
        Assert.Equal(SvgImage, File.ReadAllBytes(path));
        Assert.Equal(["✓ QR code for go.example.com/autumn saved to " + path + " (SVG)."], cli.StdoutLines);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task A_png_file_name_asks_for_png_with_size_ecc_and_no_logo_and_names_the_drawn_width()
    {
        using CliHarness cli = new();
        await ToolTestSupport.SignInWithLinkAsync(cli);
        AnswerImage(cli, ToolTestSupport.Png(1056), "image/png");
        string path = Path.Combine(cli.ScratchPath, "autumn.png");

        int exit = await cli.RunAsync("links", "qr", LinkFixtures.LinkId, "--file", path, "--size", "1024", "--ecc", "h", "--no-logo");

        Assert.Equal(ExitCodes.Success, exit);
        CapturedRequest qr = Assert.Single(cli.Requests, request => request.Uri.AbsolutePath == ToolTestSupport.QrPath);
        Assert.Equal("format=png&size=1024&ecc=H&logo=0", qr.Uri.Query.TrimStart('?'));
        Assert.Equal("image/png", qr.Headers["Accept"]);
        Assert.Equal(ToolTestSupport.Png(1056), File.ReadAllBytes(path));
        Assert.Equal(["✓ QR code for go.example.com/autumn saved to " + path + " (PNG, 1056 px wide)."], cli.StdoutLines);
    }

    [Fact]
    public async Task Json_describes_the_saved_image()
    {
        using CliHarness cli = new();
        await ToolTestSupport.SignInWithLinkAsync(cli);
        AnswerImage(cli, ToolTestSupport.Png(512), "image/png");
        string path = Path.Combine(cli.ScratchPath, "autumn.png");

        int exit = await cli.RunAsync("links", "qr", LinkFixtures.LinkId, "-o", path, "--size", "512", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonObject result = Assert.IsType<JsonObject>(JsonNode.Parse(cli.Stdout));
        Assert.Equal(LinkFixtures.LinkId, (string?)result["link_id"]);
        Assert.Equal(LinkFixtures.ShortUrl, (string?)result["short_url"]);
        Assert.Equal(LinkFixtures.ShortUrl + "/qr", (string?)result["qr_url"]);
        Assert.Equal(LinkFixtures.ShortUrl, (string?)result["encoded_url"]);
        Assert.Equal(path, (string?)result["file"]);
        Assert.Equal("png", (string?)result["format"]);
        Assert.Equal(512, (int?)result["size"]);
        Assert.Equal(512, (int?)result["width"]);
        Assert.Equal(33, (int?)result["bytes"]);
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task Edge_url_sends_the_request_there_with_the_link_host_in_the_host_header()
    {
        using CliHarness cli = new();
        await ToolTestSupport.SignInWithLinkAsync(cli);
        AnswerImage(cli, SvgImage, "image/svg+xml");
        string path = Path.Combine(cli.ScratchPath, "autumn.svg");

        int exit = await cli.RunAsync("links", "qr", LinkFixtures.LinkId, "-o", path, "--edge-url", "http://edge.test:8080/ignored");

        Assert.Equal(ExitCodes.Success, exit);
        CapturedRequest qr = Assert.Single(cli.Requests, request => request.Uri.AbsolutePath == ToolTestSupport.QrPath);
        Assert.Equal("http://edge.test:8080/autumn/qr?format=svg", qr.Uri.AbsoluteUri);
        Assert.Equal(LinkFixtures.LinkHost, qr.Headers["Host"]);
        Assert.False(qr.Headers.ContainsKey("Authorization"));
    }

    [Fact]
    public async Task Dash_writes_the_bytes_to_standard_output_without_a_status_line()
    {
        using CliHarness cli = new();
        await ToolTestSupport.SignInWithLinkAsync(cli);
        AnswerImage(cli, ToolTestSupport.Png(256), "image/png");

        int exit = await cli.RunAsync("links", "qr", LinkFixtures.LinkId, "-o", "-", "--format", "png");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(ToolTestSupport.Png(256), cli.StdoutBytes.ToArray());
        Assert.Equal(string.Empty, cli.Stdout);
    }

    [Fact]
    public async Task Dash_into_a_pipe_whose_reader_went_away_is_a_failure_of_its_own()
    {
        using CliHarness cli = new() { StdoutBytesFailure = () => new IOException("Broken pipe") };
        await ToolTestSupport.SignInWithLinkAsync(cli);
        AnswerImage(cli, ToolTestSupport.Png(256), "image/png");

        int exit = await cli.RunAsync("links", "qr", LinkFixtures.LinkId, "-o", "-", "--format", "png");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal(
            [
                "✗ Cannot write the QR code to standard output: Broken pipe.",
                "  Check that the program or file that receives the QR code is still there.",
            ],
            cli.StderrLines);
        Assert.Equal(string.Empty, cli.Stdout);
    }

    [Fact]
    public async Task Dash_keeps_the_wait_notice_of_a_rate_limited_slug_lookup_off_standard_output()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        ToolTestSupport.AnswerDomains(cli);
        cli.AnswerSequence(
            HttpMethod.Get,
            ToolTestSupport.LinksPath,
            () => CliHarness.ProblemResponse(HttpStatusCode.TooManyRequests, "rate-limited", retryAfter: TimeSpan.FromSeconds(5)),
            () => CliHarness.JsonResponse(HttpStatusCode.OK, LinkFixtures.Page(LinkFixtures.LinkObject())));
        AnswerImage(cli, SvgImage, "image/svg+xml");

        int exit = await cli.RunAsync("links", "qr", LinkFixtures.Slug, "-o", "-");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(2, cli.RequestsTo(HttpMethod.Get, ToolTestSupport.LinksPath).Count);
        Assert.Equal([TimeSpan.FromSeconds(5)], cli.Delays);
        Assert.Equal(SvgImage, cli.StdoutBytes.ToArray());
        Assert.Equal(string.Empty, cli.Stdout);
        Assert.Equal(["· Waiting 5 seconds before trying again (the server's rate limit was reached)."], cli.StderrLines);
    }

    [Fact]
    public async Task A_blank_file_name_is_refused_before_any_request()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("links", "qr", LinkFixtures.LinkId, "-o", " ");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ Name the file with -o, or leave -o out to save <slug>.<format>.", cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task Dash_refuses_png_while_standard_output_is_a_terminal()
    {
        using CliHarness cli = new() { Interactive = true };
        await ToolTestSupport.SignInWithLinkAsync(cli);

        int exit = await cli.RunAsync("links", "qr", LinkFixtures.LinkId, "-o", "-", "--format", "png");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ PNG bytes would garble the terminal. Save them with -o <file>.png.", cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
    }

    [Theory]
    [InlineData("--json", null)]
    [InlineData("--output", "yaml")]
    public async Task Dash_cannot_be_combined_with_a_machine_format(string option, string? value)
    {
        string[] format = value is null ? new[] { option } : new[] { option, value };
        using CliHarness cli = new();
        await ToolTestSupport.SignInWithLinkAsync(cli);

        int exit = await cli.RunAsync(["links", "qr", LinkFixtures.LinkId, "-o", "-", .. format]);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ -o - writes the image to standard output, so it cannot be combined with --json or --output.", cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
    }

    [Theory]
    [InlineData("63")]
    [InlineData("2049")]
    public async Task The_size_must_be_between_64_and_2048(string size)
    {
        using CliHarness cli = new();
        await ToolTestSupport.SignInWithLinkAsync(cli);

        int exit = await cli.RunAsync("links", "qr", LinkFixtures.LinkId, "--size", size);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ --size must be between 64 and 2048 pixels.", cli.StderrLines[0]);
    }

    [Theory]
    [InlineData(new[] { "--format", "svg", "-o", "a.png" }, "The file name ends in .png, but --format is svg.")]
    [InlineData(new[] { "--format", "gif" }, "--format must be svg or png.")]
    [InlineData(new[] { "--ecc", "X" }, "--ecc must be L, M, Q or H.")]
    [InlineData(new[] { "--edge-url", "edge.test:8080" }, "--edge-url must be an absolute http or https address, for example http://localhost:8080.")]
    public async Task Option_values_are_checked_before_any_request(string[] options, string message)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync(["links", "qr", LinkFixtures.LinkId, .. options]);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ " + message, cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task An_existing_file_is_replaced_only_with_force()
    {
        using CliHarness cli = new();
        await ToolTestSupport.SignInWithLinkAsync(cli);
        AnswerImage(cli, SvgImage, "image/svg+xml");
        string path = cli.WriteFile("autumn.svg", "old");

        int refused = await cli.RunAsync("links", "qr", LinkFixtures.LinkId, "-o", path);

        Assert.Equal(ExitCodes.Usage, refused);
        Assert.Equal("✗ " + path + " already exists. Add --force to replace it.", cli.StderrLines[0]);
        Assert.DoesNotContain(cli.Requests, request => request.Uri.AbsolutePath == ToolTestSupport.QrPath);
        Assert.Equal("old", File.ReadAllText(path));

        int replaced = await cli.RunAsync("links", "qr", LinkFixtures.LinkId, "-o", path, "--force");

        Assert.Equal(ExitCodes.Success, replaced);
        Assert.Equal(SvgImage, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task A_slug_that_is_a_windows_device_name_needs_a_file_name()
    {
        using CliHarness cli = new();
        await ToolTestSupport.SignInWithLinkAsync(cli, link =>
        {
            link["slug"] = "con";
            link["short_url"] = "https://go.example.com/con";
            link["qr_url"] = "https://go.example.com/con/qr";
        });

        int exit = await cli.RunAsync("links", "qr", LinkFixtures.LinkId);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ Name the file with -o, because con is a reserved file name on Windows.", cli.StderrLines[0]);
        Assert.DoesNotContain(cli.Requests, request => request.Uri.AbsolutePath == "/con/qr");
    }

    [Fact]
    public void The_default_file_name_is_the_slug_with_the_format()
    {
        Assert.Equal("autumn.png", LinkQrCommand.DefaultFileName("autumn", "png"));
        Assert.Equal("Name the file with -o, because LPT1 is a reserved file name on Windows.", Assert.Throws<CliException>(() => LinkQrCommand.DefaultFileName("LPT1", "svg")).Message);
    }

    [Theory]
    [InlineData(null, null, "svg")]
    [InlineData(null, "qr.PNG", "png")]
    [InlineData(null, "qr.svg", "svg")]
    [InlineData(null, "qr.jpg", "svg")]
    [InlineData("PNG", "qr.jpg", "png")]
    [InlineData("png", "-", "png")]
    public void The_format_comes_from_the_option_then_the_file_name(string? format, string? file, string expected)
    {
        Assert.Equal(expected, LinkQrCommand.ResolveFormat(format, file));
    }

    [Fact]
    public void The_query_is_added_to_a_qr_url_that_has_one()
    {
        Uri url = LinkQrCommand.BuildUrl("https://go.example.com/autumn/qr?v=2", null, "svg", null, "Q", noLogo: false);

        Assert.Equal("https://go.example.com/autumn/qr?v=2&format=svg&ecc=Q", url.AbsoluteUri);
    }

    [Fact]
    public async Task A_404_means_the_edge_does_not_serve_the_domain()
    {
        using CliHarness cli = new();
        await ToolTestSupport.SignInWithLinkAsync(cli);
        cli.AnswerWith(HttpMethod.Get, ToolTestSupport.QrPath, _ => new HttpResponseMessage(HttpStatusCode.NotFound));

        int exit = await cli.RunAsync("links", "qr", LinkFixtures.LinkId, "-o", Path.Combine(cli.ScratchPath, "a.svg"));

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.Equal(
            [
                "✗ The edge at go.example.com does not serve QR codes for this link: it does not know the domain or the domain is switched off.",
                "  `kyberware domains get go.example.com` shows whether the domain is switched on; for a local setup add --edge-url <address>.",
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task A_400_shows_the_problem_detail()
    {
        using CliHarness cli = new();
        await ToolTestSupport.SignInWithLinkAsync(cli);
        cli.AnswerWith(
            HttpMethod.Get,
            ToolTestSupport.QrPath,
            _ => CliHarness.ProblemResponse(HttpStatusCode.BadRequest, "validation-failed", "Query parameter 'ecc' is not valid."));

        int exit = await cli.RunAsync("links", "qr", LinkFixtures.LinkId, "-o", Path.Combine(cli.ScratchPath, "a.svg"));

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal("✗ Query parameter 'ecc' is not valid.", cli.StderrLines[0]);
    }

    [Fact]
    public async Task A_429_names_the_wait()
    {
        using CliHarness cli = new();
        await ToolTestSupport.SignInWithLinkAsync(cli);
        cli.AnswerWith(
            HttpMethod.Get,
            ToolTestSupport.QrPath,
            _ => CliHarness.ProblemResponse(HttpStatusCode.TooManyRequests, "rate-limited", retryAfter: TimeSpan.FromSeconds(20)));

        int exit = await cli.RunAsync("links", "qr", LinkFixtures.LinkId, "-o", Path.Combine(cli.ScratchPath, "a.svg"));

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal("✗ The edge's rate limit for QR codes was reached. Try again in 20 seconds.", cli.StderrLines[0]);
    }

    [Fact]
    public async Task A_redirect_is_not_followed()
    {
        using CliHarness cli = new();
        await ToolTestSupport.SignInWithLinkAsync(cli);
        cli.AnswerWith(HttpMethod.Get, ToolTestSupport.QrPath, _ =>
        {
            HttpResponseMessage response = new(HttpStatusCode.Found);
            response.Headers.Location = new Uri("https://elsewhere.example/qr");
            return response;
        });

        int exit = await cli.RunAsync("links", "qr", LinkFixtures.LinkId, "-o", Path.Combine(cli.ScratchPath, "a.svg"));

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal(["✗ The edge answered with HTTP 302.", "  Run again with --verbose to see the answer."], cli.StderrLines);
        Assert.Single(cli.Requests, request => request.Uri.AbsolutePath == ToolTestSupport.QrPath);
    }

    [Fact]
    public async Task A_page_instead_of_an_image_is_refused()
    {
        using CliHarness cli = new();
        await ToolTestSupport.SignInWithLinkAsync(cli);
        AnswerImage(cli, Encoding.UTF8.GetBytes("<html></html>"), "text/html");
        string path = Path.Combine(cli.ScratchPath, "a.svg");

        int exit = await cli.RunAsync("links", "qr", LinkFixtures.LinkId, "-o", path);

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal(["✗ The edge did not answer with a QR image.", "  Run again with --verbose to see the answer."], cli.StderrLines);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task An_unreachable_edge_names_the_edge_url_option()
    {
        using CliHarness cli = new();
        await ToolTestSupport.SignInWithLinkAsync(cli);
        cli.AnswerWith(
            HttpMethod.Get,
            ToolTestSupport.QrPath,
            _ => throw new HttpRequestException(HttpRequestError.ConnectionError, "No connection."));

        int exit = await cli.RunAsync("links", "qr", LinkFixtures.LinkId, "-o", Path.Combine(cli.ScratchPath, "a.svg"));

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal(
            [
                "✗ Cannot reach go.example.com: the connection could not be established.",
                "  `kyberware domains get go.example.com` shows whether the domain is switched on; for a local setup add --edge-url <address>.",
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task A_link_that_is_not_served_and_a_switched_off_domain_are_warned_about()
    {
        using CliHarness cli = new();
        await ToolTestSupport.SignInWithLinkAsync(cli, link => link["is_active"] = false, domainActive: false);
        AnswerImage(cli, SvgImage, "image/svg+xml");

        int exit = await cli.RunAsync("links", "qr", LinkFixtures.LinkId, "-o", Path.Combine(cli.ScratchPath, "a.svg"));

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "! The link is archived, so the edge answers 404 to every client. The QR code still encodes https://go.example.com/autumn.",
                "! The domain go.example.com is switched off, so the edge answers 404 for this link.",
            ],
            cli.StderrLines);
    }

    private static void AnswerImage(CliHarness cli, byte[] image, string mediaType) =>
        cli.AnswerWith(HttpMethod.Get, ToolTestSupport.QrPath, _ => ToolTestSupport.Bytes(image, mediaType));
}
