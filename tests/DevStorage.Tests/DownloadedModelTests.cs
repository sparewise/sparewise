using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

public sealed class DownloadedModelTests
{
    [Theory]
    [InlineData(@"C:\Users\a\Downloads\llama-3-8b.Q4_K_M.gguf", true)]
    [InlineData(@"C:\Users\a\Downloads\sdxl.safetensors", true)]
    [InlineData(@"C:\Users\a\Downloads\v1-5.CKPT", true)]
    [InlineData(@"C:\Users\a\Downloads\setup.exe", false)]
    [InlineData(@"C:\Users\a\Downloads\data.bin", false)]
    public void Model_files_in_downloads_are_marked(string path, bool model) =>
        Assert.Equal(model, new DownloadedFile(path, 1, null, null, null, false).LooksLikeAiModel);
}
