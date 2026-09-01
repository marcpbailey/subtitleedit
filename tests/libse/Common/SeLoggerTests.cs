using System;
using System.IO;
using Nikse.SubtitleEdit.Core.Common;
using Xunit;

namespace Test.Core;

public class SeLoggerTests
{
    [Fact]
    public void DebugWritesLocalDebugRecord()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"se-debug-log-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var oldDataDirectory = Configuration.DataDirectory;

        try
        {
            Configuration.DataDirectory = directory;
            SeLogger.Debug("repeat-playback anomaly=seek-stall");

            var log = File.ReadAllText(Path.Combine(directory, "debug-log.txt"));
            Assert.Contains("[DEBUG] repeat-playback anomaly=seek-stall", log);
        }
        finally
        {
            Configuration.DataDirectory = oldDataDirectory;
            Directory.Delete(directory, true);
        }
    }
}
