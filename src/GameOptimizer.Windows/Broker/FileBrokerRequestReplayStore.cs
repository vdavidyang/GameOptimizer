using System.Text;
using GameOptimizer.Core.Broker;

namespace GameOptimizer.Windows.Broker;

/// <summary>Durable one-use request IDs for short-lived Worker broker processes.</summary>
public sealed class FileBrokerRequestReplayStore(string directory) : IBrokerRequestReplayStore
{
    public BrokerRequestReplayResult TryConsume(Guid requestId, DateTimeOffset now)
    {
        if (requestId == Guid.Empty)
        {
            return new BrokerRequestReplayResult(BrokerRequestReplayStatus.Unavailable, "request id is required");
        }

        try
        {
            var replayDirectory = Directory.CreateDirectory(directory);
            if ((replayDirectory.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                return new BrokerRequestReplayResult(BrokerRequestReplayStatus.Unavailable, "broker replay directory is a reparse point");
            }

            RemoveExpiredMarkers(replayDirectory.FullName, now);
            var markerPath = Path.Combine(replayDirectory.FullName, $"{requestId:N}.request");
            using var marker = new FileStream(
                markerPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 64,
                FileOptions.WriteThrough);
            var timestamp = Encoding.ASCII.GetBytes(now.ToString("O"));
            marker.Write(timestamp);
            marker.Flush(flushToDisk: true);
            return new BrokerRequestReplayResult(BrokerRequestReplayStatus.Accepted);
        }
        catch (IOException ex) when (File.Exists(Path.Combine(directory, $"{requestId:N}.request")))
        {
            return new BrokerRequestReplayResult(BrokerRequestReplayStatus.ReplayRejected, ex.Message);
        }
        catch (Exception ex)
        {
            return new BrokerRequestReplayResult(BrokerRequestReplayStatus.Unavailable, ex.Message);
        }
    }

    private static void RemoveExpiredMarkers(string directory, DateTimeOffset now)
    {
        var cutoff = now.UtcDateTime - BrokerProtocol.RequestLifetime - TimeSpan.FromMinutes(1);
        foreach (var marker in Directory.EnumerateFiles(directory, "*.request", SearchOption.TopDirectoryOnly))
        {
            if (File.GetLastWriteTimeUtc(marker) < cutoff)
            {
                File.Delete(marker);
            }
        }
    }
}
