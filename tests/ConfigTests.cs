using System.Windows.Forms;

namespace FluxDisplay;

public sealed class ConfigTests : AppTest
{
    [Fact]
    public void MissingFileCreatesReadableDefaults()
    {
        var config = AppConfig.Load(Folder);
        Assert.True(File.Exists(ConfigPath));
        Assert.Equal("cpu_temp", config.Field1.Metric);
        Assert.Equal("gpu_temp", config.Field2.Metric);
        Assert.Equal(2, AppConfig.Load(Folder).PollIntervalSeconds);
    }

    [Fact]
    public void StringsAndNumbersRoundTripWithoutLosingPrecision()
    {
        var config = Fields("gpu_load");
        config.GpuMatch = "RTX \"50\\70\"\n2";
        config.Field1.Scale = 0.000025;
        config.PollIntervalSeconds = 0.75;
        config.Save(Folder);
        var read = AppConfig.Load(Folder);
        Assert.Equal(config.GpuMatch, read.GpuMatch);
        Assert.Equal(config.Field1.Scale, read.Field1.Scale);
        Assert.Equal(config.PollIntervalSeconds, read.PollIntervalSeconds);
        Assert.Single(Directory.GetFiles(Folder));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{bad")]
    [InlineData("{\"Field1\":null}")]
    [InlineData("{\"Field2\":{\"Metric\":\"unknown\"}}")]
    [InlineData("{\"GpuIndex\":-1}")]
    [InlineData("{\"PollIntervalSeconds\":0.1}")]
    [InlineData("{\"PollIntervalSeconds\":61}")]
    [InlineData("{\"Field2\":{\"Scale\":1e400}}")]
    [InlineData("{\"GpuIndex\":1,}")]
    public void InvalidFilesArePreservedAndReported(string input)
    {
        File.WriteAllText(ConfigPath, input);
        var config = AppConfig.Load(Folder);
        Assert.Equal(input, File.ReadAllText(ConfigPath));
        Assert.Equal(0, config.GpuIndex);
        Assert.Equal(2, config.PollIntervalSeconds);
        Assert.Equal("cpu_temp", config.Field1.Metric);
        Assert.Equal("gpu_temp", config.Field2.Metric);
        Assert.Contains("Cannot load", File.ReadAllText(LogPath));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void InvalidSaveLeavesOriginalIntact(double scale)
    {
        var config = Fields("cpu_load");
        config.Save(Folder);
        var before = File.ReadAllBytes(ConfigPath);
        config.Field1.Scale = scale;
        Assert.Throws<InvalidDataException>(() => config.Save(Folder));
        Assert.Equal(before, File.ReadAllBytes(ConfigPath));
        Assert.Single(Directory.GetFiles(Folder));
    }

    [Fact]
    public void FailedRenameCleansUpItsTemporaryFile()
    {
        Directory.CreateDirectory(ConfigPath);
        var error = Record.Exception(() => new AppConfig().Save(Folder));
        Assert.True(error is IOException or UnauthorizedAccessException);
        Assert.Empty(Directory.GetFiles(Folder));
    }

    [Fact]
    public void MissingParentDirectoryFallsBackToDefaults()
    {
        Assert.Equal("cpu_temp", AppConfig.Load(Path.Combine(Folder, "missing")).Field1.Metric);
    }

    [Fact]
    public void DecliningRestartKeepsActiveSettingsAndReopensPendingChanges()
    {
        AppConfig? running = null;
        int edits = 0;
        SettingsDialog.Edit = (current, draft) =>
        {
            if (++edits == 1)
            {
                running = current;
                draft.Field1.Metric = "ram_load";
                draft.EnableMemorySensors = true;
                draft.PollIntervalSeconds = 20;
            }
            else
            {
                Assert.Equal("ram_load", current.Field1.Metric);
                Assert.Equal(20, current.PollIntervalSeconds);
                draft.Field2.Metric = "gpu_load";
            }
        };
        Application.OnRun = () =>
        {
            NotifyIcon.OpenSettings!();
            NotifyIcon.OpenSettings!();
        };

        Assert.Equal(0, RunApp());
        Assert.Equal(2, edits);
        Assert.Equal("cpu_temp", running!.Field1.Metric);
        Assert.False(running.EnableMemorySensors);
        Assert.Equal(2, running.PollIntervalSeconds);
        var saved = AppConfig.Load(Folder);
        Assert.Equal("ram_load", saved.Field1.Metric);
        Assert.Equal("gpu_load", saved.Field2.Metric);
        Assert.True(saved.EnableMemorySensors);
        Assert.Equal(20, saved.PollIntervalSeconds);
    }
}
