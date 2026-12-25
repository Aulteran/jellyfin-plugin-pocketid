using System.Diagnostics;
using Jellyfin.Plugin.PocketId.Accounts;
using Jellyfin.Plugin.PocketId.Pictures;
using Jellyfin.Plugin.PocketId.State;
using Jellyfin.Plugin.PocketId.Testing;
using Jellyfin.Plugin.PocketId.Tests.Support;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.PocketId.Tests;

/// <summary>Copying pictures from Pocket ID, and everything that must not happen on the way.</summary>
public sealed class PictureTests : HostTest
{
    /// <summary>300 by 300 pixels, as Pocket ID makes them.</summary>
    private static readonly byte[] PngStart = Convert.FromHexString("89504E470D0A1A0A0000000D494844520000012C0000012C");

    private string ClaimAddress => $"{Host.Issuer.Issuer}/api/users/{Host.Issuer.Subject}/profile-picture.png";

    private PersonKey Person => new(Host.Issuer.Issuer, Host.Issuer.Subject);

    private Guid UserId => Assert.Single(Host.Jellyfin.Users).Id;

    private string? Current => Host.Jellyfin.GetPicture(UserId);

    [Fact]
    public async Task A_new_picture_appears_after_the_next_sign_in_and_the_old_file_goes()
    {
        await SignInAsync(Png(1));
        await WaitAsync(() => Host.Store.Current.Pictures.Length == 1);
        var first = Current!;
        Assert.Equal(Png(1), await File.ReadAllBytesAsync(first));
        Assert.Equal(Host.Jellyfin.PictureFolder, Path.GetDirectoryName(first));
        Assert.Equal([$"/api/users/{Host.Issuer.Subject}/profile-picture.png?skipCache=1"], Host.Issuer.OtherRequests);

        await SignInAsync(Png(2));
        await WaitAsync(() => !File.Exists(first));
        Assert.Equal(Png(2), await File.ReadAllBytesAsync(Current!));
        Assert.Equal([Current!], Directory.GetFiles(Host.Jellyfin.PictureFolder));
        Assert.Single(Host.Store.Current.Pictures);
        Assert.DoesNotContain(Host.Issuer.Issuer + "/api", Host.Log.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Nothing_is_written_when_the_picture_is_the_same()
    {
        await ApplyAsync(Png(1));
        var written = File.GetLastWriteTimeUtc(Current!);
        var changes = 0;
        Host.Jellyfin.Before = step => changes += step == nameof(FakeJellyfin.SetPictureAsync) ? 1 : 0;
        await ApplyAsync(Png(1));
        Assert.Equal((0, written), (changes, File.GetLastWriteTimeUtc(Current!)));
    }

    [Fact]
    public async Task A_picture_set_by_hand_stays()
    {
        await SignInWithoutPictureAsync();
        var own = Host.Jellyfin.UploadPicture(UserId, Png(9));
        await ApplyAsync(Png(1));
        Assert.Equal((own, false), (Current, OwnFiles().Length > 0));
        Assert.Equal(Png(9), await File.ReadAllBytesAsync(own));
    }

    [Fact]
    public async Task A_picture_that_replaced_the_plugins_stays_and_the_plugins_file_goes()
    {
        await ApplyAsync(Png(1));
        var own = Host.Jellyfin.UploadPicture(UserId, Png(9));
        Assert.Single(OwnFiles());
        await ApplyAsync(Png(2));
        Assert.Equal(own, Current);
        Assert.Equal(Png(9), await File.ReadAllBytesAsync(own));
        Assert.Empty(OwnFiles());
    }

    [Fact]
    public async Task A_deleted_picture_stays_away_until_there_is_another_one()
    {
        await ApplyAsync(Png(1));
        Host.Jellyfin.DeletePicture(UserId);
        await ApplyAsync(Png(1));
        Assert.Null(Current);
        await ApplyAsync(Png(2));
        Assert.Equal(Png(2), await File.ReadAllBytesAsync(Current!));
    }

    [Fact]
    public async Task A_lost_file_is_written_again()
    {
        await ApplyAsync(Png(1));
        File.Delete(Current!);
        await ApplyAsync(Png(1));
        Assert.Equal(Png(1), await File.ReadAllBytesAsync(Current!));
    }

    /// <summary>Two people can have the same picture: Pocket ID draws initials.</summary>
    [Fact]
    public async Task Accounts_with_the_same_picture_have_their_own_files()
    {
        await ApplyAsync(Png(1));
        var alice = Host.Jellyfin.FindByName("alice")!.Id;
        var first = Host.Jellyfin.GetPicture(alice)!;
        Host.Issuer.Subject = Guid.NewGuid().ToString();
        Host.Issuer.Username = "bob";
        await SignInWithoutPictureAsync();
        var bob = Host.Jellyfin.FindByName("bob")!.Id;
        await ApplyAsync(Png(1), bob);
        await ApplyAsync(Png(2), bob);
        Assert.NotEqual(first, Host.Jellyfin.GetPicture(bob));
        Assert.True(File.Exists(first));
        Assert.Equal(2, Host.Store.Current.Pictures.Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_picture_that_somebody_sets_in_the_same_moment_stays(bool hadOurs)
    {
        if (hadOurs)
        {
            await ApplyAsync(Png(1));
        }

        string? own = null;
        Host.Jellyfin.Before = step => own ??= step == nameof(FakeJellyfin.SetPictureAsync)
            ? Host.Jellyfin.UploadPicture(UserId, Png(9)) : null;
        await SignInAsync(Png(2));
        await WaitAsync(() => own is not null && Host.Clock.Waits.Contains(TimeSpan.FromSeconds(2)));
        Assert.Equal(own, Current);
        Assert.Equal(Png(9), await File.ReadAllBytesAsync(own!));
    }

    [Fact]
    public async Task A_change_that_Jellyfin_loses_is_made_again()
    {
        await ApplyAsync(Png(1));
        var old = Current;
        var changes = 0;
        Host.Jellyfin.After = step =>
        {
            // The first two are undone by someone who saves an older copy of the user.
            if (step == nameof(FakeJellyfin.SetPictureAsync) && ++changes <= 2)
            {
                Host.Jellyfin.ForgetPicture(UserId, changes == 1 ? old : null);
            }
        };
        await SignInAsync(Png(2));
        await WaitAsync(() => !File.Exists(old));
        Assert.Equal(3, changes);
        Assert.Equal(Png(2), await File.ReadAllBytesAsync(Current!));
        Assert.Contains(TimeSpan.FromSeconds(2), Host.Clock.Waits);
    }

    [Fact]
    public async Task A_change_that_Jellyfin_never_keeps_is_given_up_and_the_old_picture_is_still_there()
    {
        await ApplyAsync(Png(1));
        var old = Current!;
        var changes = 0;
        Host.Jellyfin.After = step =>
        {
            if (step == nameof(FakeJellyfin.SetPictureAsync))
            {
                changes++;
                Host.Jellyfin.ForgetPicture(UserId, old);
            }
        };
        await SignInAsync(Png(2));
        await WaitForLogAsync("not_kept");
        Assert.Equal((4, old, true), (changes, Current, File.Exists(old)));
    }

    [Theory]
    [InlineData("unlinked")]
    [InlineData("removed")]
    [InlineData("other issuer")]
    [InlineData("other account")]
    [InlineData("account deleted")]
    public async Task What_changed_during_the_download_counts(string change)
    {
        await SignInWithoutPictureAsync();
        var id = UserId;
        var target = id;
        switch (change)
        {
            case "unlinked":
                Host.Store.Update(s => s.WithoutLink(Person));
                break;
            case "removed":
                Host.Store.Update(s => s.WithLink(s.LinkOf(Person)! with { Access = AccessState.Removed }));
                break;
            case "other issuer":
                Host.Configure(s => s with { IssuerUrl = "https://id.example.com" });
                break;
            case "other account":
                target = Host.Jellyfin.Add("carol").Id;
                break;
            case "account deleted":
                Host.Jellyfin.Delete(id);
                break;
        }

        Assert.True(await Host.Accounts.ApplyPictureAsync(Person, target, new Picture(Png(1), ".png")));
        Assert.Null(Host.Jellyfin.GetPicture(target));
        Assert.False(Directory.Exists(Host.Jellyfin.PictureFolder));
        Assert.Empty(Host.Store.Current.Pictures);
    }

    [Fact]
    public async Task Unlinking_leaves_the_picture_and_forgets_the_record()
    {
        await ApplyAsync(Png(1));
        Host.Store.Update(s => s.WithoutLink(Person));
        Assert.Empty(Host.Store.Current.Pictures);
        Assert.True(File.Exists(Current));
    }

    /// <summary>The claim is signed, but it must not be able to point the server at anything else.</summary>
    [Theory]
    [InlineData("http://localhost:1/api/users/{sub}/profile-picture.png")]
    [InlineData("http://169.254.169.254/api/users/{sub}/profile-picture.png")]
    [InlineData("https://localhost:{port}/api/users/{sub}/profile-picture.png")]
    [InlineData("http://user:pass@localhost:{port}/api/users/{sub}/profile-picture.png")]
    [InlineData("http://127.0.0.1:{port}/api/users/{sub}/profile-picture.png")]
    [InlineData("{issuer}.example.com/api/users/{sub}/profile-picture.png")]
    [InlineData("{issuer}/api/users/{sub}/../../settings")]
    [InlineData("{issuer}/api/users/00000000-0000-0000-0000-000000000000/profile-picture.png")]
    [InlineData("{issuer}/api/users/{sub}/profile-picture.png?next=1")]
    [InlineData("{issuer}/api/users/{sub}/profile-picture.png#x")]
    [InlineData("/api/users/{sub}/profile-picture.png")]
    [InlineData("file:///etc/hosts")]
    [InlineData("")]
    public async Task Any_other_address_is_not_asked(string claim)
    {
        Host.Issuer.PictureAnswer = Answer("image/png", Png(1));
        Host.Issuer.Picture = claim.Replace("{issuer}", Host.Issuer.Issuer, StringComparison.Ordinal)
            .Replace("{port}", new Uri(Host.Issuer.Issuer).Port.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{sub}", Host.Issuer.Subject, StringComparison.Ordinal);
        await Browser.SignInAsync();
        await WaitForLogAsync("other_address");
        Assert.Empty(Host.Issuer.OtherRequests);
        Assert.Null(Current);
    }

    [Theory]
    [InlineData("../../../api/settings")]
    [InlineData("person-1")]
    [InlineData("{22222222-2222-2222-2222-222222222222}")]
    public void A_subject_that_is_not_an_ID_of_Pocket_ID_has_no_picture(string subject) => Assert.False(PictureDownload.IsPictureOf(
        new PersonKey("https://id.example.com", subject), $"https://id.example.com/api/users/{subject}/profile-picture.png"));

    [Fact]
    public async Task The_request_carries_nothing_about_the_person()
    {
        HeaderDictionary? headers = null;
        Host.Issuer.PictureAnswer = context =>
        {
            headers = new HeaderDictionary(context.Request.Headers.ToDictionary(h => h.Key, h => h.Value));
            return Answer("image/png", Png(1))(context);
        };
        await DownloadAsync();
        Assert.Equal(["Host"], headers!.Keys.Where(k => k != "traceparent"));
    }

    [Fact]
    public async Task Redirects_are_not_followed()
    {
        await using var other = await FakeOidcIssuer.StartAsync();
        other.PictureAnswer = Answer("image/png", Png(1));
        foreach (var target in new[] { other.Issuer + "/x.png", "/elsewhere.png" })
        {
            Host.Issuer.OtherRequests.Clear();
            Host.Issuer.PictureAnswer = context =>
            {
                context.Response.Redirect(target);
                return Task.CompletedTask;
            };
            Assert.Equal("status_302", await RefusalAsync());
            Assert.Single(Host.Issuer.OtherRequests);
        }

        Assert.Empty(other.OtherRequests);
    }

    [Theory]
    [InlineData("image/png", PngOf + "0000100000001000", ".png")]
    [InlineData("image/png", PngOf + "0000000100000001", ".png")]
    // An application segment with a thumbnail that says it is huge, a table, a fill byte, then the size.
    [InlineData("image/jpeg", "FFD8FFE00008FFC0FFFFFFFFFFC40003AAFFFFC0001108" + "10001000" + "03", ".jpg")]
    [InlineData("IMAGE/PNG; x=1", "FFD8FFC2001108" + "012C012C" + "03", ".jpg")]
    [InlineData("image/webp", WebP + "56503820" + "00000000" + "000000" + "9D012A" + "00100010", ".webp")]
    [InlineData("image/webp", WebP + "5650384C" + "00000000" + "2F" + "FFCFFF03", ".webp")]
    [InlineData("image/webp", WebP + "56503858" + "0A000000" + "00000000" + "FF0F00" + "FF0F00", ".webp")]
    public async Task The_type_is_what_the_file_really_is(string type, string start, string extension)
    {
        var content = Convert.FromHexString(start);
        Host.Issuer.PictureAnswer = Answer(type, content);
        var picture = await DownloadAsync();
        Assert.Equal((extension, true), (picture.Extension, content.SequenceEqual(picture.Content)));
    }

    [Theory]
    [InlineData("too_many_pixels", PngOf + "0000100100000001")]
    [InlineData("too_many_pixels", PngOf + "0000000100001001")]
    [InlineData("too_many_pixels", PngOf + "FFFFFFFFFFFFFFFF")]
    [InlineData("too_many_pixels", "FFD8FFE00004AAAAFFC0001108" + "10010001" + "03")]
    [InlineData("too_many_pixels", "FFD8FFCF001108" + "0001FFFF" + "03")]
    [InlineData("too_many_pixels", WebP + "56503820" + "00000000" + "000000" + "9D012A" + "01100100")]
    [InlineData("too_many_pixels", WebP + "56503820" + "00000000" + "000000" + "9D012A" + "01000110")]
    [InlineData("too_many_pixels", WebP + "5650384C" + "00000000" + "2F" + "00100000")]
    [InlineData("too_many_pixels", WebP + "5650384C" + "00000000" + "2F" + "00000004")]
    [InlineData("too_many_pixels", WebP + "56503858" + "0A000000" + "00000000" + "001000" + "000000")]
    [InlineData("too_many_pixels", WebP + "56503858" + "0A000000" + "00000000" + "000000" + "000001")]
    // Without a size, or cut off before it.
    [InlineData("not_a_picture", "89504E470D0A1A0A")]
    [InlineData("not_a_picture", PngOf + "00000001000000")]
    [InlineData("not_a_picture", PngOf + "0000000000000001")]
    [InlineData("not_a_picture", "89504E470D0A1A0A0000000D49444154" + "0000000100000001")]
    [InlineData("not_a_picture", "FFD8FFE000104A46")]
    [InlineData("not_a_picture", "FFD8FFE0FFFF4A46")]
    [InlineData("not_a_picture", "FFD8FFE00000FFC0001108" + "00010001" + "03")]
    [InlineData("not_a_picture", "FFD8FFC0001108" + "00000001" + "03")]
    [InlineData("not_a_picture", "FFD8FFDA0003AAFFC0001108" + "00010001" + "03")]
    [InlineData("not_a_picture", "FFD8FFD9FFC0001108" + "00010001" + "03")]
    [InlineData("not_a_picture", "FFD8FFFFFF")]
    [InlineData("not_a_picture", "FFD8FFE00004AAAA00C0001108" + "00010001" + "03")]
    [InlineData("not_a_picture", WebP)]
    [InlineData("not_a_picture", WebP + "56503820" + "00000000" + "000000" + "000000" + "01000100")]
    [InlineData("not_a_picture", WebP + "5650384C" + "00000000" + "00" + "00000000")]
    [InlineData("not_a_picture", WebP + "414C5048" + "0A000000" + "00000000" + "000000" + "000000")]
    public async Task A_picture_that_is_huge_or_does_not_say_its_size_is_not_used(string reason, string content)
    {
        Host.Issuer.PictureAnswer = Answer("image/png", Convert.FromHexString(content));
        Assert.Equal(reason, await RefusalAsync());
    }

    [Theory]
    [InlineData("image/svg+xml", "PHN2Zy8+")]
    [InlineData("image/png", "PHN2Zy8+")]
    [InlineData("image/svg+xml", "iVBORw0KGgo=")]
    [InlineData("text/html", "iVBORw0KGgo=")]
    [InlineData(null, "iVBORw0KGgo=")]
    [InlineData("image/png", "R0lGODlhAQABAA==")]
    [InlineData("image/png", "UklGRgAAAABXQVZF")]
    [InlineData("image/png", "UklGRgAAAABXRUI=")]
    [InlineData("image/png", "iVBORw0K")]
    [InlineData("image/png", "")]
    public async Task Anything_else_is_not_a_picture(string? type, string content)
    {
        Host.Issuer.PictureAnswer = Answer(type, Convert.FromBase64String(content));
        Assert.Equal("not_a_picture", await RefusalAsync());
    }

    [Fact]
    public async Task The_largest_picture_is_read_and_one_byte_more_is_not()
    {
        var content = new byte[PictureDownload.MaxBytes + 1];
        PngStart.CopyTo(content, 0);
        Host.Issuer.PictureAnswer = Answer("image/png", content[..^1]);
        Assert.Equal(PictureDownload.MaxBytes, (await DownloadAsync()).Content.Length);
        Host.Issuer.PictureAnswer = Answer("image/png", content);
        Assert.Equal("too_large", await RefusalAsync());
    }

    [Fact]
    public async Task An_endless_answer_without_a_length_is_not_read_to_the_end()
    {
        long sent = 0;
        Host.Issuer.PictureAnswer = async context =>
        {
            context.Response.ContentType = "image/png";
            var part = new byte[65536];
            PngStart.CopyTo(part, 0);
            for (; sent < 200_000_000 && !context.RequestAborted.IsCancellationRequested; sent += part.Length)
            {
                await context.Response.Body.WriteAsync(part, context.RequestAborted);
            }
        };
        Assert.Equal("too_large", await RefusalAsync());
        Assert.InRange(sent, 1, 50_000_000);
    }

    /// <summary>The headers come at once and then one byte at a time, which HttpClient's own limit does not see.</summary>
    [Fact]
    public async Task A_slow_answer_ends_in_time()
    {
        Host.Issuer.PictureAnswer = async context =>
        {
            context.Response.ContentType = "image/png";
            for (var i = 0; i < 100; i++)
            {
                await context.Response.Body.WriteAsync(PngStart.AsMemory(i % 8, 1), context.RequestAborted);
                await context.Response.Body.FlushAsync(context.RequestAborted);
                await Task.Delay(100, context.RequestAborted);
            }
        };
        var watch = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new PictureDownload(Host.PocketId)
        {
            Limit = TimeSpan.FromMilliseconds(500),
        }.GetAsync(Person, CancellationToken.None));
        Assert.InRange(watch.Elapsed, TimeSpan.FromMilliseconds(400), TimeSpan.FromSeconds(5));
        Assert.InRange(new PictureDownload(Host.PocketId).Limit, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task A_sign_in_does_not_wait_and_only_one_picture_is_copied_at_a_time()
    {
        var release = new TaskCompletionSource();
        int running = 0, most = 0;
        Host.Issuer.Picture = ClaimAddress;
        Host.Issuer.PictureAnswer = async context =>
        {
            most = Math.Max(most, Interlocked.Increment(ref running));
            await release.Task.WaitAsync(context.RequestAborted);
            Interlocked.Decrement(ref running);
            await Answer("image/png", Png(1))(context);
        };
        for (var i = 0; i < 3; i++)
        {
            await Browser.SignInAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }

        await WaitAsync(() => !Host.Issuer.OtherRequests.IsEmpty);
        Assert.Null(Current);
        release.SetResult();
        await WaitAsync(() => Host.Issuer.OtherRequests.Count == 3 && Host.Store.Current.Pictures.Length == 1);
        Assert.Equal(1, most);
    }

    [Fact]
    public async Task The_queue_has_an_end()
    {
        Host.Issuer.PictureAnswer = context => Task.Delay(Timeout.Infinite, context.RequestAborted);
        var identity = new PocketIdIdentity(Person, "alice", null) { Picture = ClaimAddress };
        Host.Pictures.Add(identity, Guid.NewGuid());
        await WaitAsync(() => !Host.Issuer.OtherRequests.IsEmpty);
        for (var i = 0; i < PictureCopier.Capacity; i++)
        {
            Host.Pictures.Add(identity, Guid.NewGuid());
        }

        Assert.DoesNotContain("too_many_waiting", Host.Log.Text, StringComparison.Ordinal);
        Host.Pictures.Add(identity, Guid.NewGuid());
        Assert.Contains("too_many_waiting", Host.Log.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Jellyfin_stops_at_once_during_a_download()
    {
        var ended = new TaskCompletionSource();
        Host.Issuer.PictureAnswer = context =>
        {
            context.RequestAborted.Register(ended.SetResult);
            return Task.Delay(Timeout.Infinite, context.RequestAborted);
        };
        Host.Issuer.Picture = ClaimAddress;
        await Browser.SignInAsync();
        await WaitAsync(() => !Host.Issuer.OtherRequests.IsEmpty);
        var watch = Stopwatch.StartNew();
        await Host.RestartAsync();
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(5));
        await ended.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.DoesNotContain("was not used", Host.Log.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failure_stops_neither_the_sign_in_nor_the_next_picture()
    {
        Host.Issuer.Picture = ClaimAddress;
        await Browser.SignInAsync();
        await WaitForLogAsync("status_404");

        Host.Jellyfin.Before = step =>
        {
            if (step == nameof(FakeJellyfin.SetPictureAsync))
            {
                throw new InvalidOperationException("text that must not be logged");
            }
        };
        await SignInAsync(Png(1));
        await WaitForLogAsync(nameof(InvalidOperationException));
        Assert.DoesNotContain("text that must not be logged", Host.Log.Text, StringComparison.Ordinal);

        Host.Jellyfin.Before = null;
        await SignInAsync(Png(1));
        await WaitAsync(() => Host.Store.Current.Pictures.Length == 1);
        Assert.Equal(Png(1), await File.ReadAllBytesAsync(Current!));
    }

    [Fact]
    public async Task Without_a_claim_nothing_happens()
    {
        Host.Issuer.PictureAnswer = Answer("image/png", Png(1));
        await SignInWithoutPictureAsync();
        await SignInAsync(Png(1));
        await WaitAsync(() => Host.Store.Current.Pictures.Length == 1);
        Assert.Single(Host.Issuer.OtherRequests);
        Assert.DoesNotContain("was not used", Host.Log.Text, StringComparison.Ordinal);
    }

    private const string PngOf = "89504E470D0A1A0A0000000D49484452";
    private const string WebP = "524946460000000057454250";

    private static byte[] Png(byte content) => [.. PngStart, content];

    private static Func<HttpContext, Task> Answer(string? type, byte[] content) => async context =>
    {
        context.Response.ContentType = type;
        await context.Response.Body.WriteAsync(content);
    };

    private static async Task WaitAsync(Func<bool> done)
    {
        for (var watch = Stopwatch.StartNew(); !done(); await Task.Delay(10))
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), "It did not happen within 10 seconds.");
        }
    }

    private Task WaitForLogAsync(string text) => WaitAsync(() => Host.Log.Text.Contains(text, StringComparison.Ordinal));

    private async Task SignInWithoutPictureAsync()
    {
        Host.Issuer.Picture = null;
        await Browser.SignInAsync();
    }

    private async Task SignInAsync(byte[] picture)
    {
        Host.Issuer.Picture = ClaimAddress;
        Host.Issuer.PictureAnswer = Answer("image/png", picture);
        await Browser.SignInAsync();
    }

    private string[] OwnFiles() =>
        Directory.Exists(Host.Jellyfin.PictureFolder) ? Directory.GetFiles(Host.Jellyfin.PictureFolder) : [];

    /// <summary>Does what the copier does after a download, without the background.</summary>
    private async Task ApplyAsync(byte[] content, Guid? user = null)
    {
        if (Host.Jellyfin.Users.Count == 0)
        {
            await SignInWithoutPictureAsync();
        }

        var id = user ?? UserId;
        if (!await Host.Accounts.ApplyPictureAsync(Person, id, new Picture(content, ".png")))
        {
            Assert.True(await Host.Accounts.ApplyPictureAsync(Person, id, new Picture(content, ".png")));
        }
    }

    private Task<Picture> DownloadAsync() => new PictureDownload(Host.PocketId).GetAsync(Person, CancellationToken.None);

    private async Task<string> RefusalAsync() =>
        (await Assert.ThrowsAsync<PictureRefusedException>(DownloadAsync)).Message;
}
