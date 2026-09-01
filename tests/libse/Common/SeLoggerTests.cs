using System;
using System.IO;
using Nikse.SubtitleEdit.Core.Common;
using Xunit;

namespace Test.Core;

public class SeLoggerTests
{
    [Fact]
    public void TraceWritesLocalTraceRecord()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"se-trace-log-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var oldDataDirectory = Configuration.DataDirectory;

        try
        {
            Configuration.DataDirectory = directory;
            SeLogger.Trace("repeat-playback anomaly=seek-stall");

            var log = File.ReadAllText(Path.Combine(directory, "trace-log.txt"));
            Assert.Contains("[TRACE] repeat-playback anomaly=seek-stall", log);
        }
        finally
        {
            Configuration.DataDirectory = oldDataDirectory;
            Directory.Delete(directory, true);
        }
    }
}
