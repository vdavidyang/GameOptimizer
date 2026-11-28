using System.Security.AccessControl;
using System.Security.Principal;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Settings;
using Xunit;

namespace GameOptimizer.Windows.Tests;

public sealed class SettingsReadAccessTests
{
    [Fact]
    public void Load_ReadDeniedOnOwnedTemporaryFile_IsTransientAndCannotWriteSystem()
    {
        var directory = Path.Combine(Path.GetTempPath(), "GameOptimizerSettingsAccess", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var file = new FileInfo(Path.Combine(directory, "games.json"));
        File.WriteAllText(file.FullName, "{}");
        var original = file.GetAccessControl();
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var denied = file.GetAccessControl();
            denied.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.ReadData, AccessControlType.Deny));
            file.SetAccessControl(denied);
            Assert.Throws<UnauthorizedAccessException>(() => File.ReadAllText(file.FullName));

            var result = new JsonGameSettingsStore(file.FullName).Load();
            Assert.Equal(SettingsLoadOutcome.Transient, result.Outcome);
            Assert.False(result.CanApplyToSystem);
        }
        finally
        {
            file.SetAccessControl(original);
            Directory.Delete(directory, recursive: true);
        }
    }
}
