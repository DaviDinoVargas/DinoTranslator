using System.IO;
using System.Net;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DinoTranslator.Desktop.Services.Plus;
using DinoTranslator.Shared.Social;

namespace DinoTranslator.Desktop.Tests;

/// <summary>Anexos do chat no app: nome seguro, endereço interno, fotos sem metadados e a fila de envio.</summary>
public sealed class AttachmentsTests
{
    [Theory]
    [InlineData("foto.jpg", "foto.jpg")]
    [InlineData(@"C:\Users\dino\Desktop\relatório.pdf", "relatório.pdf")]
    [InlineData("../../etc/passwd", "passwd")]
    [InlineData("fatura\u202Efdp.exe", "faturafdp.exe")]
    [InlineData("a<b>c:d\"e|f?g*h.txt", "abcdefgh.txt")]
    [InlineData("nome com ponto no fim. . ", "nome com ponto no fim")]
    [InlineData("", "arquivo")]
    [InlineData("...", "arquivo")]
    [InlineData("linha\nnova.txt", "linhanova.txt")]
    public void Nome_do_arquivo_fica_seguro(string name, string expected) =>
        Assert.Equal(expected, AttachmentLimits.CleanFileName(name));

    [Fact]
    public void Nome_comprido_mantem_a_extensao()
    {
        var clean = AttachmentLimits.CleanFileName(new string('a', 300) + ".docx");

        Assert.Equal(AttachmentLimits.MaxFileNameLength, clean.Length);
        Assert.EndsWith("a.docx", clean);
    }

    [Fact]
    public void So_o_endereco_exato_do_app_vira_anexo()
    {
        var id = Guid.NewGuid();

        Assert.True(AttachmentResources.TryParse(AttachmentResources.Url(id), out var parsed));
        Assert.Equal(id, parsed);
        Assert.False(AttachmentResources.TryParse(AttachmentResources.Url(id) + "?x=1", out _));
        Assert.False(AttachmentResources.TryParse(AttachmentResources.Origin + "../" + id.ToString("N"), out _));
        Assert.False(AttachmentResources.TryParse("https://anexos.invalid.exemplo.com/" + id.ToString("N"), out _));
        Assert.False(AttachmentResources.TryParse(AttachmentResources.Origin + id.ToString("D"), out _));
    }

    [Fact]
    public void Foto_da_conta_tem_endereco_proprio()
    {
        var id = Guid.NewGuid();

        Assert.True(AttachmentResources.TryParse(AttachmentResources.AvatarUrl(id), out var parsed, out var avatar));
        Assert.Equal(id, parsed);
        Assert.True(avatar);
        Assert.True(AttachmentResources.TryParse(AttachmentResources.Url(id), out _, out avatar));
        Assert.False(avatar);
        // A foto não passa por anexo (e vice-versa): cada uma vai para a rota certa do servidor.
        Assert.False(AttachmentResources.TryParse(AttachmentResources.AvatarUrl(id), out _));
        Assert.False(AttachmentResources.TryParse(AttachmentResources.AvatarUrl(id) + "/x", out _, out _));
        Assert.False(AttachmentResources.TryParse(AttachmentResources.Origin + "avatar/../" + id.ToString("N"), out _, out _));
    }

    private static byte[] Photo(int width, int height, ushort orientation, string camera)
    {
        var pixels = new byte[width * height * 3];
        // Metade de cima vermelha, para conferir a rotação.
        for (var y = 0; y < height / 2; y++)
        {
            for (var x = 0; x < width; x++)
            {
                pixels[((y * width) + x) * 3 + 2] = 255;
            }
        }
        var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr24, null, pixels, width * 3);
        var metadata = new BitmapMetadata("jpg") { CameraModel = camera, Comment = "casa da praia" };
        metadata.SetQuery("System.Photo.Orientation", orientation);
        var encoder = new JpegBitmapEncoder { QualityLevel = 95 };
        encoder.Frames.Add(BitmapFrame.Create(source, null, metadata, null));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }

    private static BitmapFrame Decode(byte[] bytes) =>
        BitmapDecoder.Create(new MemoryStream(bytes), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];

    [Fact]
    public void Foto_perde_os_metadados_e_fica_de_pe()
    {
        var original = Photo(40, 20, 6, "Celular Secreto 9000");
        Assert.Contains("Celular Secreto 9000", Encoding.ASCII.GetString(original));

        var clean = ImagePrivacy.Clean(original)!;
        var frame = Decode(clean);

        Assert.DoesNotContain("Celular Secreto", Encoding.ASCII.GetString(clean));
        Assert.DoesNotContain("casa da praia", Encoding.ASCII.GetString(clean));
        Assert.Equal(20, frame.PixelWidth);
        Assert.Equal(40, frame.PixelHeight);
        Assert.Null((frame.Metadata as BitmapMetadata)?.CameraModel);
    }

    [Fact]
    public void Foto_enorme_diminui_e_outros_formatos_vao_como_estao()
    {
        var big = ImagePrivacy.Clean(Photo(3000, 1000, 1, "x"))!;
        var frame = Decode(big);

        Assert.Equal(ImagePrivacy.MaxSide, frame.PixelWidth);
        Assert.InRange(frame.PixelHeight, 852, 854);
        Assert.Null(ImagePrivacy.Clean("GIF89a......"u8.ToArray()));
        Assert.Null(ImagePrivacy.Clean([0xFF, 0xD8, 0xFF, 0, 1, 2]));
    }

    private sealed class FakeServer
    {
        public List<string> Uploaded { get; } = [];
        public List<Guid> Discarded { get; } = [];
        public string? Fail { get; set; }
        public TaskCompletionSource? Gate { get; set; }

        public async Task<ApiResult<AttachmentInfo>> UploadAsync(string name, byte[] content, CancellationToken token)
        {
            if (Gate is { } gate)
            {
                await gate.Task;
            }
            lock (Uploaded)
            {
                Uploaded.Add(name);
            }
            return Fail is { } error
                ? new(null, error, HttpStatusCode.RequestEntityTooLarge)
                : new(new AttachmentInfo(Guid.NewGuid(), name, "audio/webm", AttachmentKind.Audio, content.Length), null, HttpStatusCode.OK);
        }

        public Task DiscardAsync(Guid id)
        {
            lock (Discarded)
            {
                Discarded.Add(id);
            }
            return Task.CompletedTask;
        }
    }

    private static async Task SettledAsync(ChatUploads uploads)
    {
        for (var i = 0; i < 200 && uploads.Busy; i++)
        {
            await Task.Delay(10);
        }
        Assert.False(uploads.Busy);
    }

    [Fact]
    public async Task Fila_manda_cada_anexo_e_tira_os_que_nao_foram_usados()
    {
        var server = new FakeServer();
        var uploads = new ChatUploads(server.UploadAsync, server.DiscardAsync);

        Assert.Null(uploads.AddBytes("voz.webm", [1, 2, 3], AttachmentKind.Audio));
        Assert.Null(uploads.AddBytes("outra.webm", [4, 5], AttachmentKind.Audio));
        await SettledAsync(uploads);
        var removed = uploads.Items[1];
        await uploads.RemoveAsync(removed);

        Assert.Single(uploads.ReadyIds);
        Assert.Equal([removed.Uploaded!.Id], server.Discarded);

        uploads.Sent();
        Assert.Empty(uploads.Items);
        await uploads.DisposeAsync();
        Assert.Single(server.Discarded);
    }

    [Fact]
    public async Task Fila_respeita_limites_e_mostra_falhas()
    {
        var server = new FakeServer { Fail = "Seu espaço de arquivos está cheio." };
        var uploads = new ChatUploads(server.UploadAsync, server.DiscardAsync) { MaxFileSize = 10 };

        Assert.NotNull(uploads.AddBytes("grande.webm", new byte[11], AttachmentKind.Audio));
        uploads.AddBytes("cheio.webm", [1], AttachmentKind.Audio);
        await SettledAsync(uploads);

        Assert.True(uploads.HasFailures);
        Assert.Equal("Seu espaço de arquivos está cheio.", uploads.Items.Single().Error);

        server.Fail = null;
        await uploads.RemoveAsync(uploads.Items.Single());
        for (var i = 0; i < AttachmentLimits.MaxPerMessage; i++)
        {
            Assert.Null(uploads.AddBytes($"{i}.webm", [1], AttachmentKind.Audio));
        }
        Assert.NotNull(uploads.AddBytes("demais.webm", [1], AttachmentKind.Audio));
        await SettledAsync(uploads);
        await uploads.DisposeAsync();
        Assert.Equal(AttachmentLimits.MaxPerMessage, server.Discarded.Count);
    }

    [Fact]
    public async Task Tirar_durante_o_envio_apaga_do_servidor_quando_terminar()
    {
        var server = new FakeServer { Gate = new TaskCompletionSource() };
        var uploads = new ChatUploads(server.UploadAsync, server.DiscardAsync);

        uploads.AddBytes("voz.webm", [1], AttachmentKind.Audio);
        await uploads.RemoveAsync(uploads.Items.Single());
        server.Gate.SetResult();
        for (var i = 0; i < 200 && server.Discarded.Count == 0; i++)
        {
            await Task.Delay(10);
        }

        Assert.Empty(uploads.Items);
        Assert.Single(server.Discarded);
    }

    [Fact]
    public void Arquivo_salvo_fica_marcado_como_vindo_da_internet()
    {
        var path = Path.Combine(Path.GetTempPath(), $"dinotranslator-anexo-{Guid.NewGuid():N}.exe");
        File.WriteAllBytes(path, [0x4D, 0x5A]);
        try
        {
            Assert.True(DownloadMark.Apply(path));
            Assert.Contains("ZoneId=3", File.ReadAllText(path + ":Zone.Identifier"));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
