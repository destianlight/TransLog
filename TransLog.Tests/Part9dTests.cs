using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TransLog.Web.Data;
using TransLog.Web.Notes;

namespace TransLog.Tests;

/// <summary>
/// Part 9d: one video per note (up to 30 seconds; Part 9f: 5 minutes) on driver and office notes, with a still picture made on the phone.
/// The file type comes from the recording itself; videos are only played, never checked by the AI; a video alone is a note.
/// </summary>
public class Part9dTests(TestApp app) : IClassFixture<TestApp>
{
    private readonly Scenario _s = new(app);

    /// <summary>The first bytes of a WebM recording (Android Chrome), plus some padding.</summary>
    public static byte[] Webm(int size = 4000) => Part9cTests.Webm(size);

    /// <summary>The first bytes of an MP4 video (iPhone Safari), plus some padding.</summary>
    public static byte[] Mp4(int size = 4000)
    {
        var b = new byte[size];
        new byte[] { 0, 0, 0, 0x18, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'i', (byte)'s', (byte)'o', (byte)'m' }.CopyTo(b, 0);
        new Random(size).NextBytes(b.AsSpan(12));
        return b;
    }

    public sealed record Film(byte[] Video, string? Seconds, byte[]? Thumb = null, string FileName = "video.webm");

    /// <summary>Posts a note the way page-note-queue.js does (driver) or page-note-form.js (office), with a video.</summary>
    private static async Task<HttpResponseMessage> SendAsync(Browser b, bool office, Dictionary<string, string> fields,
        IReadOnlyList<Film> films, params NoteFlow.Photo[] photos)
    {
        var page = office ? "/company/notes/new" : "/driver/notes/new";
        var token = await NoteFlow.TokenAsync(b, page);
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(Guid.NewGuid().ToString()), "clientKey");
        foreach (var (name, value) in fields)
            form.Add(new StringContent(value), name);
        for (var i = 0; i < photos.Length; i++)
        {
            var p = new ByteArrayContent(photos[i].Bytes);
            p.Headers.ContentType = new("image/jpeg");
            form.Add(p, "photo_" + i, "photo.jpg");
            if (photos[i].StepId is int s)
                form.Add(new StringContent(s.ToString()), "step_" + i);
        }
        for (var i = 0; i < films.Count; i++)
        {
            var v = new ByteArrayContent(films[i].Video);
            v.Headers.ContentType = new("application/octet-stream");
            form.Add(v, "video_" + i, films[i].FileName);
            if (films[i].Seconds is string secs)
                form.Add(new StringContent(secs), "videoSecs_" + i);
            if (films[i].Thumb is byte[] thumb)
            {
                var t = new ByteArrayContent(thumb);
                t.Headers.ContentType = new("image/jpeg");
                form.Add(t, "videoThumb_" + i, "video-thumb.jpg");
            }
        }
        var request = new HttpRequestMessage(HttpMethod.Post, page + "?handler=Send") { Content = form };
        request.Headers.Add("RequestVerificationToken", token);
        return await b.Client.SendAsync(request);
    }

    internal static async Task<int> SendOkAsync(Browser b, bool office, Dictionary<string, string> fields, IReadOnlyList<Film> films, params NoteFlow.Photo[] photos)
    {
        var r = await SendAsync(b, office, fields, films, photos);
        var body = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == HttpStatusCode.OK, body);
        return JsonDocument.Parse(body).RootElement.GetProperty("id").GetInt32();
    }

    private Task<List<NoteAttachment>> AttachmentsAsync(int noteId) =>
        NoteFlow.InDbAsync(app, db => db.NoteAttachments.IgnoreQueryFilters().AsNoTracking().Where(a => a.NoteId == noteId).OrderBy(a => a.SortOrder).ToListAsync());

    [Fact]
    public async Task A_driver_sends_a_video_alone_and_both_sides_can_play_it()
    {
        var owner = await _s.CompanyWithOwnerAsync("Video Test One", "owner@video-one.test");
        await NoteFlow.AddDriverWithLoginAsync(app, owner, "Sipho", "Videoone", "0829940001");
        var phone = await _s.LoginAsync("0829940001", "driver1");

        // The form offers recording a video.
        var formPage = await NoteFlow.HtmlAsync(phone, "/driver/notes/new");
        Assert.Contains("id=\"noteFilm\"", formPage);
        Assert.Contains("data-max-videos=\"1\"", formPage);
        Assert.Contains("data-max-video-seconds=\"300\"", formPage); // Part 9f: 5 minutes
        Assert.Contains("id=\"noteCamView\"", formPage);

        var video = Webm(5000);
        var still = TestJpeg.Make(320, 180);
        var id = await SendOkAsync(phone, false, new(), new[] { new Film(video, "24", still) });

        var film = Assert.Single(await AttachmentsAsync(id));
        Assert.Equal(NoteAttachmentKind.Video, film.Kind);
        Assert.Equal("video/webm", film.ContentType);
        Assert.Equal(24, film.DurationSeconds);
        Assert.Equal(5000, film.Bytes);
        Assert.EndsWith(".webm", film.FilePath);
        Assert.NotNull(film.ThumbPath);
        Assert.Null(film.AiResult);
        Assert.Null(film.StepId);
        Assert.Equal(64, film.Sha256!.Length);
        Assert.True(File.Exists(Path.Combine(app.FilesRoot, film.FilePath)));

        // His note page plays it with its still picture; the file comes back as it was, and from any point.
        var page = await NoteFlow.HtmlAsync(phone, "/driver/notes/" + id);
        Assert.Contains("data-note-video=\"" + film.Id + "\"", page);
        Assert.Contains("Video · 0:24", WebUtility.HtmlDecode(page));
        Assert.Contains("<video controls", page);
        Assert.Contains("poster=", page);
        Assert.Contains("/files/note/" + film.Id + "/thumb", page);
        var file = await phone.GetAsync("/files/note/" + film.Id);
        Assert.Equal(HttpStatusCode.OK, file.StatusCode);
        Assert.Equal("video/webm", file.Content.Headers.ContentType!.MediaType);
        Assert.Equal(video, await file.Content.ReadAsByteArrayAsync());
        var part = new HttpRequestMessage(HttpMethod.Get, "/files/note/" + film.Id);
        part.Headers.Range = new RangeHeaderValue(0, 9);
        var partial = await phone.Client.SendAsync(part);
        Assert.Equal(HttpStatusCode.PartialContent, partial.StatusCode);
        Assert.Equal(10, (await partial.Content.ReadAsByteArrayAsync()).Length);
        var thumb = await phone.GetAsync("/files/note/" + film.Id + "/thumb");
        Assert.Equal(HttpStatusCode.OK, thumb.StatusCode);
        Assert.Equal("image/jpeg", thumb.Content.Headers.ContentType!.MediaType);

        // My notes shows the still picture and a video camera.
        var mine = await NoteFlow.HtmlAsync(phone, "/driver/notes");
        Assert.Contains("data-videos=\"1\"", mine);
        Assert.Contains("/files/note/" + film.Id + "/thumb", mine);

        // The office sees and plays it too.
        Assert.Contains("data-videos=\"1\"", await NoteFlow.HtmlAsync(owner, "/company/notes"));
        Assert.Contains("data-note-video=\"" + film.Id + "\"", await NoteFlow.HtmlAsync(owner, "/company/notes/" + id));
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync("/files/note/" + film.Id)).StatusCode);
    }

    [Fact]
    public async Task One_video_per_note_unknown_or_too_big_files_skipped_and_the_length_kept_within_5_minutes()
    {
        var owner = await _s.CompanyWithOwnerAsync("Video Test Two", "owner@video-two.test");
        await NoteFlow.AddDriverWithLoginAsync(app, owner, "Lerato", "Videotwo", "0829940002");
        var phone = await _s.LoginAsync("0829940002", "driver1");

        // An MP4 said to be 400 s (kept as 300, Part 9f) with a still picture that is not a JPEG (not kept); a second video is not read.
        var id = await SendOkAsync(phone, false, new() { ["text"] = "Tyre flat, see video" }, new[]
        {
            new Film(Mp4(), "400", new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, "video.mp4"),
            new Film(Webm(), "10"),
        });
        var film = Assert.Single(await AttachmentsAsync(id));
        Assert.Equal("video/mp4", film.ContentType);
        Assert.EndsWith(".mp4", film.FilePath);
        Assert.Equal(300, film.DurationSeconds);
        Assert.Null(film.ThumbPath);

        // No still picture: the page has no poster, the list shows the video camera.
        var page = await NoteFlow.HtmlAsync(phone, "/driver/notes/" + id);
        Assert.Contains("Video · 5:00", WebUtility.HtmlDecode(page));
        Assert.DoesNotContain("poster=", page);

        // Not a video: skipped, and a note with nothing else is empty.
        var notVideo = await SendAsync(phone, false, new(), new[] { new Film(new byte[40], "5") });
        Assert.Equal(HttpStatusCode.BadRequest, notVideo.StatusCode);
        Assert.Contains("Write something or add a photo, a voice note or a video", await notVideo.Content.ReadAsStringAsync());

        // Too big: skipped, never the note.
        var big = await SendOkAsync(phone, false, new() { ["text"] = "Too long a video" }, new[] { new Film(Webm(NoteRules.MaxVideoBytes + 1), "30") });
        Assert.Empty(await AttachmentsAsync(big));

        // No length from the phone.
        var noLength = await SendOkAsync(phone, false, new(), new[] { new Film(Webm(), null) });
        Assert.Null(Assert.Single(await AttachmentsAsync(noLength)).DurationSeconds);
    }

    [Fact]
    public async Task A_video_on_a_plan_note_is_not_checked_and_other_drivers_cannot_play_it()
    {
        var owner = await _s.CompanyWithOwnerAsync("Video Test Three", "owner@video-three.test");
        Assert.Equal(HttpStatusCode.Redirect, (await Scenario.PostToAsync(owner, "/company/notes/setup", "/company/notes/setup?handler=AddCategory",
            new() { ["name"] = "Load covered" })).StatusCode);
        var load = await NoteFlow.CategoryIdAsync(app, "Video Test Three", "Load covered");
        Assert.Equal(HttpStatusCode.Redirect, (await Scenario.PostToAsync(owner, "/company/notes/setup", "/company/notes/setup?handler=AddStep",
            new() { ["categoryId"] = load.ToString(), ["name"] = "Trailer from the back", ["instruction"] = "", ["insight"] = "The back flap is closed." })).StatusCode);
        var backStep = await NoteFlow.InDbAsync(app, db => db.NoteSteps.IgnoreQueryFilters().Where(x => x.CategoryId == load).Select(x => x.Id).SingleAsync());
        await NoteFlow.AddDriverWithLoginAsync(app, owner, "Thabo", "Videothree", "0829940003");
        await NoteFlow.AddDriverWithLoginAsync(app, owner, "Naledi", "Videofour", "0829940004");

        var phone = await _s.LoginAsync("0829940003", "driver1");
        var id = await SendOkAsync(phone, false, new() { ["categoryId"] = load.ToString() }, new[] { new Film(Webm(), "12", TestJpeg.Make(320, 180)) },
            new NoteFlow.Photo(TestJpeg.Make(1200, 900), backStep));
        var all = await AttachmentsAsync(id);
        var photo = Assert.Single(all, a => a.Kind == NoteAttachmentKind.Photo);
        var film = Assert.Single(all, a => a.Kind == NoteAttachmentKind.Video);
        // The photo in its step goes to the AI check (it may already be done by the worker; Part 9e: extra photos are not checked); the video never does.
        Assert.NotNull(photo.AiResult);
        Assert.Null(film.AiResult);
        Assert.Null(film.StepId);

        // The list shows the photo first (the video's still picture only when there is no photo).
        var mine = await NoteFlow.HtmlAsync(phone, "/driver/notes");
        Assert.Contains("/files/note/" + photo.Id + "/thumb", mine);

        var other = await _s.LoginAsync("0829940004", "driver1");
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync("/files/note/" + film.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync("/files/note/" + film.Id + "/thumb")).StatusCode);
    }

    [Fact]
    public async Task The_office_adds_a_note_with_a_video_and_voice_notes_still_work_beside_it()
    {
        var owner = await _s.CompanyWithOwnerAsync("Video Test Four", "owner@video-four.test");
        Assert.Contains("id=\"noteFilm\"", await NoteFlow.HtmlAsync(owner, "/company/notes/new"));
        var token = await NoteFlow.TokenAsync(owner, "/company/notes/new");
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(Guid.NewGuid().ToString()), "clientKey");
        var v = new ByteArrayContent(Mp4());
        form.Add(v, "video_0", "video.mp4");
        form.Add(new StringContent("18"), "videoSecs_0");
        var a = new ByteArrayContent(Part9cTests.Webm());
        form.Add(a, "voice_0", "voice.webm");
        form.Add(new StringContent("7"), "voiceSecs_0");
        var request = new HttpRequestMessage(HttpMethod.Post, "/company/notes/new?handler=Send") { Content = form };
        request.Headers.Add("RequestVerificationToken", token);
        var r = await owner.Client.SendAsync(request);
        var body = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == HttpStatusCode.OK, body);
        var id = JsonDocument.Parse(body).RootElement.GetProperty("id").GetInt32();

        var all = await AttachmentsAsync(id);
        Assert.Equal(NoteAttachmentKind.Video, Assert.Single(all, x => x.Kind == NoteAttachmentKind.Video).Kind);
        // The same WebM bytes as a voice note stay a voice note (the field name says which it is).
        Assert.Equal("audio/webm", Assert.Single(all, x => x.Kind == NoteAttachmentKind.Voice).ContentType);
        var page = WebUtility.HtmlDecode(await NoteFlow.HtmlAsync(owner, "/company/notes/" + id));
        Assert.Contains("Video · 0:18", page);
        Assert.Contains("Voice note 1 · 0:07", page);
    }
}

/// <summary>Part 9d: the video rules alone.</summary>
public class NoteVideoRuleTests
{
    [Fact]
    public void The_file_type_comes_from_the_recording()
    {
        Assert.Equal(("video/webm", ".webm"), NoteRules.VideoFormat(Part9dTests.Webm()));
        Assert.Equal(("video/mp4", ".mp4"), NoteRules.VideoFormat(Part9dTests.Mp4()));
        Assert.Null(NoteRules.VideoFormat(Part9cTests.Ogg()));
        Assert.Null(NoteRules.VideoFormat(TestJpeg.Make(100, 100)));
        Assert.Null(NoteRules.VideoFormat(new byte[] { 0x1A, 0x45, 0xDF, 0xA3 }));
        Assert.Null(NoteRules.VideoFormat(null));
    }

    [Fact]
    public void Lengths_stay_within_5_minutes()
    {
        Assert.Equal(24, NoteRules.VideoSeconds(24));
        Assert.Equal(300, NoteRules.VideoSeconds(301));
        Assert.Equal(31, NoteRules.VideoSeconds(31));
        Assert.Null(NoteRules.VideoSeconds(0));
        Assert.Null(NoteRules.VideoSeconds(-3));
        Assert.Null(NoteRules.VideoSeconds(null));
        Assert.Equal(1, NoteRules.MaxVideos);
        Assert.True(NoteRules.MaxVideoBytes >= 20 * 1024 * 1024); // 5 minutes at 360p is about 17 MB
        Assert.True(NoteRules.MaxRequestBytes > NoteRules.MaxVideoBytes + 20 * 1024 * 1024);
    }
}
