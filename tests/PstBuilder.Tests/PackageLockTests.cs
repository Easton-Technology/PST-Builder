using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace PstBuilder.Tests
{
    /// <summary>The shipped libraries restore with a committed packages.lock.json, so every build resolves the
    /// same package versions and content hashes (RestorePackagesWithLockFile in Directory.Build.targets).</summary>
    public class PackageLockTests
    {
        [Theory]
        [InlineData("src/PstBuilder")]
        [InlineData("src/PstBuilder.Eml")]
        [InlineData("src/PstBuilder.Pim")]
        [InlineData("src/PstBuilder.All")]
        public void Library_HasALockFile_ForEveryTargetFramework(string project)
        {
            string lockPath = Path.Combine(RepoRoot(), project, "packages.lock.json");
            Assert.True(File.Exists(lockPath), $"{project}/packages.lock.json is missing.");
            using var doc = JsonDocument.Parse(File.ReadAllText(lockPath));
            var frameworks = doc.RootElement.GetProperty("dependencies").EnumerateObject().Select(p => p.Name).ToArray();
            Assert.Contains(".NETStandard,Version=v2.0", frameworks);
            Assert.Contains("net8.0", frameworks);
        }

        [Fact]
        public void EmlLock_PinsMimeKitWithAContentHash()
        {
            string lockPath = Path.Combine(RepoRoot(), "src/PstBuilder.Eml", "packages.lock.json");
            Assert.True(File.Exists(lockPath), "src/PstBuilder.Eml/packages.lock.json is missing.");
            using var doc = JsonDocument.Parse(File.ReadAllText(lockPath));
            foreach (var tfm in doc.RootElement.GetProperty("dependencies").EnumerateObject())
            {
                var mimeKit = tfm.Value.GetProperty("MimeKit");
                Assert.Equal("Direct", mimeKit.GetProperty("type").GetString());
                Assert.False(string.IsNullOrEmpty(mimeKit.GetProperty("resolved").GetString()));
                Assert.False(string.IsNullOrEmpty(mimeKit.GetProperty("contentHash").GetString()));
            }
        }

        private static string RepoRoot()
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "PstBuilder.sln"))) return dir.FullName;
            throw new InvalidOperationException("Repository root (PstBuilder.sln) not found above the test output.");
        }
    }
}
