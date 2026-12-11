using System.Text.Json;
using PhoneBox.Agent;
using Xunit;

/// <summary>
/// The Pet widget's characters: the agent reads a folder of PNG frames (&lt;animation&gt;_&lt;n&gt;.png) and an optional
/// pet.json into the frame list the panel draws from, and serves only those frames.
/// </summary>
public sealed class PetSpritesTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("phonebox-pets-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    // a PNG header is all the agent reads: signature, then the IHDR chunk with width and height
    private void Frame(string pet, string file, int w = 64, int h = 48)
    {
        Directory.CreateDirectory(Path.Combine(_dir, pet));
        var b = new byte[33];
        new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R' }.CopyTo(b, 0);
        b[16] = (byte)(w >> 24); b[17] = (byte)(w >> 16); b[18] = (byte)(w >> 8); b[19] = (byte)w;
        b[20] = (byte)(h >> 24); b[21] = (byte)(h >> 16); b[22] = (byte)(h >> 8); b[23] = (byte)h;
        File.WriteAllBytes(Path.Combine(_dir, pet, file), b);
    }

    private static JsonElement Json(object o) => JsonSerializer.SerializeToElement(o);

    [Fact]
    public void Frames_are_counted_up_to_the_first_gap()
    {
        foreach (var f in new[] { "idle_0.png", "idle_1.png", "idle_2.png", "idle_4.png", "thinking_0.png", "notes.txt", "Idle_0.png", "wave_1.png" })
            Frame("cat", f, 120, 90);
        var m = Json(PetSprites.Manifest(_dir, "cat")!);
        Assert.Equal(3, m.GetProperty("anims").GetProperty("idle").GetProperty("n").GetInt32());
        Assert.Equal(1, m.GetProperty("anims").GetProperty("thinking").GetProperty("n").GetInt32());
        Assert.False(m.GetProperty("anims").TryGetProperty("wave", out _)); // no frame 0
        Assert.Equal(120, m.GetProperty("w").GetInt32());
        Assert.Equal(90, m.GetProperty("h").GetInt32());
        Assert.Equal("bottom", m.GetProperty("anchor").GetString());
        Assert.Equal(6, m.GetProperty("anims").GetProperty("idle").GetProperty("fps").GetDouble());
    }

    [Fact]
    public void Pet_json_sets_the_pace_the_anchor_and_the_transitions()
    {
        Frame("cat", "idle_0.png"); Frame("cat", "listening_0.png"); Frame("cat", "headphones-on_0.png");
        File.WriteAllText(Path.Combine(_dir, "cat", "pet.json"), """
            {"fps": 4, "anchor": "center", "anims": {"listening": {"fps": 8}},
             "transitions": {"idle>listening": "headphones-on", "*>sleeping": "missing"}}
            """);
        var m = Json(PetSprites.Manifest(_dir, "cat")!);
        Assert.Equal(4, m.GetProperty("anims").GetProperty("idle").GetProperty("fps").GetDouble());
        Assert.Equal(8, m.GetProperty("anims").GetProperty("listening").GetProperty("fps").GetDouble());
        Assert.Equal("center", m.GetProperty("anchor").GetString());
        var t = m.GetProperty("transitions");
        Assert.Equal("headphones-on", t.GetProperty("idle>listening").GetString());
        Assert.False(t.TryGetProperty("*>sleeping", out _)); // an animation the folder does not have
    }

    [Fact]
    public void Padded_frame_numbers_are_not_frames()
    {
        Frame("cat", "idle_0.png"); Frame("cat", "idle_01.png"); Frame("cat", "walk_00.png");
        var m = Json(PetSprites.Manifest(_dir, "cat")!);
        Assert.Equal(1, m.GetProperty("anims").GetProperty("idle").GetProperty("n").GetInt32());
        Assert.False(m.GetProperty("anims").TryGetProperty("walk", out _));
        Assert.Null(PetSprites.FramePath(_dir, "cat", "idle_01.png"));
    }

    [Fact]
    public void Stray_files_do_not_push_a_real_animation_out()
    {
        for (var i = 0; i < PetSprites.MaxAnims + 5; i++) Frame("cat", $"a{i:D3}_1.png");   // no frame 0: not animations
        Frame("cat", "idle_0.png");
        var anims = Json(PetSprites.Manifest(_dir, "cat")!).GetProperty("anims");
        Assert.True(anims.TryGetProperty("idle", out _));
    }

    [Fact]
    public void A_huge_frame_is_left_out()
    {
        Frame("cat", "idle_0.png");
        Frame("cat", "idle_1.png", PetSprites.MaxSide + 1, 8);
        var m = Json(PetSprites.Manifest(_dir, "cat")!);
        Assert.Equal(1, m.GetProperty("anims").GetProperty("idle").GetProperty("n").GetInt32());
    }

    [Fact]
    public void A_file_that_is_not_a_png_is_not_a_frame()
    {
        Frame("cat", "idle_0.png");
        File.WriteAllBytes(Path.Combine(_dir, "cat", "idle_1.png"), [0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10]);   // a JPEG
        var m = Json(PetSprites.Manifest(_dir, "cat")!);
        Assert.Equal(1, m.GetProperty("anims").GetProperty("idle").GetProperty("n").GetInt32());
    }

    [Fact]
    public void A_cut_header_or_a_left_out_frame_is_not_served()
    {
        Frame("cat", "idle_0.png");
        Frame("cat", "idle_1.png");
        var path = Path.Combine(_dir, "cat", "idle_1.png");
        File.WriteAllBytes(path, File.ReadAllBytes(path)[..24]);   // cut inside its header
        Frame("cat", "walk_0.png", PetSprites.MaxSide + 1, 8);
        var m = Json(PetSprites.Manifest(_dir, "cat")!);
        Assert.Equal(1, m.GetProperty("anims").GetProperty("idle").GetProperty("n").GetInt32());
        Assert.Null(PetSprites.FramePath(_dir, "cat", "idle_1.png"));
        Assert.Null(PetSprites.FramePath(_dir, "cat", "walk_0.png"));
    }

    [Fact]
    public void An_animation_counts_its_largest_frame()
    {
        Frame("cat", "idle_0.png", 10, 10);
        Frame("cat", "idle_1.png", 100, 50);
        var idle = Json(PetSprites.Manifest(_dir, "cat")!).GetProperty("anims").GetProperty("idle");
        Assert.Equal(5000, idle.GetProperty("px").GetInt64());
    }

    [Fact]
    public void A_name_ending_in_a_line_break_is_not_a_frame()
    {
        Frame("cat", "idle_0.png");
        if (OperatingSystem.IsWindows()) return;   // no such file names there
        Frame("cat", "wave_0.png\n");
        var anims = Json(PetSprites.Manifest(_dir, "cat")!).GetProperty("anims");
        Assert.False(anims.TryGetProperty("wave", out _));
        Assert.False(PetSprites.ValidName("cat\n"));
    }

    [Fact]
    public void A_bad_anchor_in_pet_json_falls_back_to_the_bottom()
    {
        Frame("cat", "idle_0.png");
        File.WriteAllText(Path.Combine(_dir, "cat", "pet.json"), """{"anchor": false, "fps": "fast"}""");
        var m = Json(PetSprites.Manifest(_dir, "cat")!);
        Assert.Equal("bottom", m.GetProperty("anchor").GetString());
        Assert.Equal(6, m.GetProperty("fps").GetDouble());
    }

    [Fact]
    public void The_stamp_changes_with_the_frames()
    {
        Frame("cat", "idle_0.png");
        var before = Json(PetSprites.Manifest(_dir, "cat")!).GetProperty("v").GetString();
        Frame("cat", "idle_1.png");
        Assert.NotEqual(before, Json(PetSprites.Manifest(_dir, "cat")!).GetProperty("v").GetString());
    }

    [Fact]
    public void Only_frames_of_a_plain_name_are_served()
    {
        Frame("cat", "idle_0.png");
        File.WriteAllText(Path.Combine(_dir, "secret.png"), "x");
        Assert.NotNull(PetSprites.FramePath(_dir, "cat", "idle_0.png"));
        Assert.Null(PetSprites.FramePath(_dir, "cat", "pet.json"));
        Assert.Null(PetSprites.FramePath(_dir, "..", "secret.png"));
        Assert.Null(PetSprites.FramePath(_dir, "cat", "../secret.png"));
        Assert.Null(PetSprites.FramePath(_dir, "Cat", "idle_0.png"));
        Assert.Null(PetSprites.Manifest(_dir, "../cat"));
        Assert.Null(PetSprites.Manifest(_dir, "dog"));
    }

    [Fact]
    public void The_list_holds_folders_with_frames()
    {
        Frame("cat", "idle_0.png");
        Frame("dog", "readme.png");
        Directory.CreateDirectory(Path.Combine(_dir, "empty"));
        Assert.Equal(["cat"], PetSprites.List(_dir));
        Assert.Empty(PetSprites.List(Path.Combine(_dir, "none")));
    }
}
