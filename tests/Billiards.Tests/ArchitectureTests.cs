using System;
using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace Billiards.Tests
{
    public sealed class ArchitectureTests
    {
        private static readonly Regex CommentPattern = new Regex(
            @"//.*?$|/\*.*?\*/",
            RegexOptions.Multiline | RegexOptions.Singleline | RegexOptions.Compiled);

        [Fact]
        public void PhysicsLayer_HasZeroGodotReferences()
        {
            string physicsDir = Path.Combine(FindRepoRoot(), "src", "Physics");
            string[] files = Directory.GetFiles(physicsDir, "*.cs", SearchOption.AllDirectories);
            Assert.NotEmpty(files);

            foreach (string file in files)
            {
                string code = StripComments(File.ReadAllText(file));
                Assert.DoesNotContain("using Godot", code, StringComparison.Ordinal);
                Assert.DoesNotContain("Godot.", code, StringComparison.Ordinal);
            }
        }

        [Fact]
        public void GameLayer_HasZeroRigidBody3DUsage()
        {
            string gameDir = Path.Combine(FindRepoRoot(), "src", "Game");
            string[] files = Directory.GetFiles(gameDir, "*.cs", SearchOption.AllDirectories);
            Assert.NotEmpty(files);

            foreach (string file in files)
            {
                string code = StripComments(File.ReadAllText(file));
                Assert.DoesNotContain("RigidBody3D", code, StringComparison.Ordinal);
            }
        }

        private static string StripComments(string source)
        {
            return CommentPattern.Replace(source, string.Empty);
        }

        [Fact]
        public void SourceCode_HasZeroHardcodedLocalhostUrls()
        {
            string srcDir = Path.Combine(FindRepoRoot(), "src");
            string[] files = Directory.GetFiles(srcDir, "*.cs", SearchOption.AllDirectories);
            Assert.NotEmpty(files);

            string[] forbidden =
            {
                "http://" + "localhost",
                "https://" + "localhost",
                "ws://" + "localhost",
                "wss://" + "localhost"
            };

            foreach (string file in files)
            {
                string content = File.ReadAllText(file);
                foreach (string pattern in forbidden)
                {
                    Assert.DoesNotContain(pattern, content, StringComparison.OrdinalIgnoreCase);
                }
            }
        }

        private static string FindRepoRoot()
        {
            DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "billiards.csproj")))
                {
                    return dir.FullName;
                }
                dir = dir.Parent;
            }

            throw new DirectoryNotFoundException("Could not locate repository root containing billiards.csproj.");
        }
    }
}
