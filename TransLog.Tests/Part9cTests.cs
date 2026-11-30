using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TransLog.Web.Data;
using TransLog.Web.Notes;

namespace TransLog.Tests;

/// <summary>
/// Part 9c: voice notes (up to 3 per note, 2 minutes each) on driver and office notes. The file type comes from the
/// recording itself; voice notes are only played, never checked by the AI; a voice note alone is a note.
/// </summary>
public class Part9cTests(TestApp app) : IClassFixture<TestApp>
{
    private readonly Scenario _s = new(app);

    /// <summary>The first bytes of a recording as the phones make them, plus some padding.</summary>
    public static byte[] Webm(int size = 2000) => Make(new byte[] { 0x1A, 0x45, 0xDF, 0xA3 }, size);

    public static byte[] Ogg(int size = 2000) => Make("OggS"u8.ToArray(), size);

    public static byte[] Mp4(int size = 2000) => Make(new byte[] { 0, 0, 0, 0x20, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'M', (byte)'4', (byte)'A', (byte)' ' }, size);

    private static byte[] Make(byte[] head, int size)
    {
        var b = new byte[size];
        head.CopyTo(b, 0);
        new Random(size + head[0]).NextBytes(b.AsSpan(head.Length));
        return b;
    }

    public sealed record Voice(byte[] Audio, string? Seconds, string FileName = "voice.webm");

    /// <summary>Posts a note the way page-note-queue.js does (driver) or page-note-form.js (office), with voice notes.</summary>
    private static async Task<HttpResponseMessage> SendAsync(Browser b, bool office, Dictionary<string, string> fields,
        IReadOnlyList<Voice> voices, params NoteFlow.Photo[] photos)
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
        for (var i = 0; i < voices.Count; i++)
        {
            var v = new ByteArrayContent(voices[i].Audio);
            v.Headers.ContentType = new("application/octet-stream");
            form.Add(v, "voice_" + i, voices[i].FileName);
            if (voices[i].Seconds is string secs)
                form.Add(new StringContent(secs), "voiceSecs_" + i);
        }
        var request = new HttpRequestMessage(HttpMethod.Post, page + "?handler=Send") { Content = form };
        request.Headers.Add("RequestVerificationToken", token);
        return await b.Client.SendAsync(request);
    }

    private static async Task<int> SendOkAsync(Browser b, bool office, Dictionary<string, string> fields, IReadOnlyList<Voice> voices, params NoteFlow.Photo[] photos)
    {
        var r = await SendAsync(b, office, fields, voices, photos);
        var body = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == HttpStatusCode.OK, body);
        return JsonDocument.Parse(body).RootElement.GetProperty("id").GetInt32();
    }

    private Task<List<NoteAttachment>> AttachmentsAsync(int noteId) =>
        NoteFlow.InDbAsync(app, db => db.NoteAttachments.IgnoreQueryFilters().AsNoTracking().Where(a => a.NoteId == noteId).OrderBy(a => a.SortOrder).ToListAsync());

    [Fact]
    public async Task A_driver_sends_a_voice_note_alone_and_both_sides_can_play_it()
    {
        var owner = await _s.CompanyWithOwnerAsync("Voice Test One", "owner@voice-one.test");
        await NoteFlow.AddDriverWithLoginAsync(app, owner, "Musa", "Voiceone", "0829930001");
        var phone = await _s.LoginAsync("0829930001", "driver1");

        // The form offers recording.
        var formPage = await NoteFlow.HtmlAsync(phone, "/driver/notes/new");
        Assert.Contains("id=\"noteRecord\"", formPage);
        Assert.Contains("data-max-voices=\"3\"", formPage);
        Assert.Contains("data-max-seconds=\"120\"", formPage);

        var audio = Webm(3000);
        var id = await SendOkAsync(phone, false, new(), new[] { new Voice(audio, "45") });

        var voice = Assert.Single(await AttachmentsAsync(id));
        Assert.Equal(NoteAttachmentKind.Voice, voice.Kind);
        Assert.Equal("audio/webm", voice.ContentType);
        Assert.Equal(45, voice.DurationSeconds);
        Assert.Equal(3000, voice.Bytes);
        Assert.EndsWith(".webm", voice.FilePath);
        Assert.Null(voice.ThumbPath);
        Assert.Null(voice.AiResult);
        Assert.Equal(64, voice.Sha256!.Length);
        Assert.True(File.Exists(Path.Combine(app.FilesRoot, voice.FilePath)));

        // His note page plays it; the file comes back as it was, and from any point.
        var page = await NoteFlow.HtmlAsync(phone, "/driver/notes/" + id);
        Assert.Contains("data-note-voice=\"" + voice.Id + "\"", page);
        // Razor encodes "·", so the page is decoded first.
        Assert.Contains("Voice note 1 · 0:45", WebUtility.HtmlDecode(page));
        Assert.Contains("<audio controls", page);
        var file = await phone.GetAsync("/files/note/" + voice.Id);
        Assert.Equal(HttpStatusCode.OK, file.StatusCode);
        Assert.Equal("audio/webm", file.Content.Headers.ContentType!.MediaType);
        Assert.Equal(audio, await file.Content.ReadAsByteArrayAsync());
        var part = new HttpRequestMessage(HttpMethod.Get, "/files/note/" + voice.Id);
        part.Headers.Range = new RangeHeaderValue(0, 3);
        var partial = await phone.Client.SendAsync(part);
        Assert.Equal(HttpStatusCode.PartialContent, partial.StatusCode);
        Assert.Equal(4, (await partial.Content.ReadAsByteArrayAsync()).Length);

        // My notes shows a microphone.
        Assert.Contains("data-voices=\"1\"", await NoteFlow.HtmlAsync(phone, "/driver/notes"));

        // The office sees and plays it too.
        Assert.Contains("data-voices=\"1\"", await NoteFlow.HtmlAsync(owner, "/company/notes"));
        Assert.Contains("data-note-voice=\"" + voice.Id + "\"", await NoteFlow.HtmlAsync(owner, "/company/notes/" + id));
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync("/files/note/" + voice.Id)).StatusCode);
    }

    [Fact]
    public async Task At_most_three_voice_notes_unknown_files_skipped_and_the_length_kept_within_two_minutes()
    {
        var owner = await _s.CompanyWithOwnerAsync("Voice Test Two", "owner@voice-two.test");
        await NoteFlow.AddDriverWithLoginAsync(app, owner, "Zanele", "Voicetwo", "0829930002");
        var phone = await _s.LoginAsync("0829930002", "driver1");

        // Not a recording (skipped), Ogg said to be 500 s (kept as 120), MP4 without a length, and a fourth one (not read).
        var id = await SendOkAsync(phone, false, new() { ["text"] = "Engine noise, listen" }, new[]
        {
            new Voice(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14 }, "10"),
            new Voice(Ogg(), "500", "voice.ogg"),
            new Voice(Mp4(), null, "voice.m4a"),
            new Voice(Webm(), "30"),
        });
        var voices = await AttachmentsAsync(id);
        Assert.Equal(2, voices.Count);
        Assert.All(voices, v => Assert.Equal(NoteAttachmentKind.Voice, v.Kind));
        Assert.Equal(new[] { "audio/ogg", "audio/mp4" }, voices.Select(v => v.ContentType).ToArray());
        Assert.Equal(120, voices[0].DurationSeconds);
        Assert.Null(voices[1].DurationSeconds);
        Assert.EndsWith(".m4a", voices[1].FilePath);

        var page = await NoteFlow.HtmlAsync(phone, "/driver/notes/" + id);
        Assert.Contains("Voice note 1 · 2:00", WebUtility.HtmlDecode(page));
        Assert.Contains("Voice note 2<", page);

        // A note with only a recording that cannot be used is empty.
        var empty = await SendAsync(phone, false, new(), new[] { new Voice(new byte[20], "5") });
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.Contains("Write something or add a photo, a voice note or a video", await empty.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Voice_notes_on_a_plan_note_are_not_checked_and_other_drivers_cannot_play_them()
    {
        var owner = await _s.CompanyWithOwnerAsync("Voice Test Three", "owner@voice-three.test");
        Assert.Equal(HttpStatusCode.Redirect, (await Scenario.PostToAsync(owner, "/company/notes/setup", "/company/notes/setup?handler=AddCategory",
            new() { ["name"] = "Load covered" })).StatusCode);
        var load = await NoteFlow.CategoryIdAsync(app, "Voice Test Three", "Load covered");
        Assert.Equal(HttpStatusCode.Redirect, (await Scenario.PostToAsync(owner, "/company/notes/setup", "/company/notes/setup?handler=AddStep",
            new() { ["categoryId"] = load.ToString(), ["name"] = "Trailer from the back", ["instruction"] = "", ["insight"] = "The back flap is closed." })).StatusCode);
        var backStep = await NoteFlow.InDbAsync(app, db => db.NoteSteps.IgnoreQueryFilters().Where(x => x.CategoryId == load).Select(x => x.Id).SingleAsync());
        await NoteFlow.AddDriverWithLoginAsync(app, owner, "Peter", "Voicethree", "0829930003");
        await NoteFlow.AddDriverWithLoginAsync(app, owner, "Ayanda", "Voicefour", "0829930004");

        var phone = await _s.LoginAsync("0829930003", "driver1");
        var id = await SendOkAsync(phone, false, new() { ["categoryId"] = load.ToString() }, new[] { new Voice(Webm(), "12") },
            new NoteFlow.Photo(TestJpeg.Make(1200, 900), backStep));
        var all = await AttachmentsAsync(id);
        var photo = Assert.Single(all, a => a.Kind == NoteAttachmentKind.Photo);
        var voice = Assert.Single(all, a => a.Kind == NoteAttachmentKind.Voice);
        // The photo in its step goes to the AI check (it may already be done by the worker; Part 9e: extra photos are not checked); the voice note never does.
        Assert.NotNull(photo.AiResult);
        Assert.Null(voice.AiResult);
        Assert.Null(voice.StepId);

        var other = await _s.LoginAsync("0829930004", "driver1");
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync("/files/note/" + voice.Id)).StatusCode);
    }

    [Fact]
    public async Task The_office_adds_a_note_with_a_voice_note()
    {
        var owner = await _s.CompanyWithOwnerAsync("Voice Test Four", "owner@voice-four.test");
        Assert.Contains("id=\"noteRecord\"", await NoteFlow.HtmlAsync(owner, "/company/notes/new"));
        var id = await SendOkAsync(owner, true, new(), new[] { new Voice(Mp4(), "75", "voice.m4a") });
        var voice = Assert.Single(await AttachmentsAsync(id));
        Assert.Equal(NoteAttachmentKind.Voice, voice.Kind);
        Assert.Equal(75, voice.DurationSeconds);
        Assert.Contains("Voice note 1 · 1:15", WebUtility.HtmlDecode(await NoteFlow.HtmlAsync(owner, "/company/notes/" + id)));
    }
}

/// <summary>Part 9c: the voice note rules alone.</summary>
public class NoteVoiceRuleTests
{
    [Fact]
    public void The_file_type_comes_from_the_recording()
    {
        Assert.Equal(("audio/webm", ".webm"), NoteRules.VoiceFormat(Part9cTests.Webm()));
        Assert.Equal(("audio/ogg", ".ogg"), NoteRules.VoiceFormat(Part9cTests.Ogg()));
        Assert.Equal(("audio/mp4", ".m4a"), NoteRules.VoiceFormat(Part9cTests.Mp4()));
        Assert.Null(NoteRules.VoiceFormat(TestJpeg.Make(100, 100)));
        Assert.Null(NoteRules.VoiceFormat(new byte[] { 0x1A, 0x45, 0xDF }));
        Assert.Null(NoteRules.VoiceFormat(null));
    }

    [Fact]
    public void Lengths_stay_within_two_minutes_and_read_as_minutes_and_seconds()
    {
        Assert.Equal(45, NoteRules.VoiceSeconds(45));
        Assert.Equal(120, NoteRules.VoiceSeconds(600));
        Assert.Null(NoteRules.VoiceSeconds(0));
        Assert.Null(NoteRules.VoiceSeconds(null));
        Assert.Equal("0:05", NoteRules.Duration(5));
        Assert.Equal("2:00", NoteRules.Duration(120));
    }
}
