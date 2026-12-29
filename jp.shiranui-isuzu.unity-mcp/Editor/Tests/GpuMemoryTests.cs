using NUnit.Framework;

using UnityEngine;
using UnityEngine.Rendering;

using UnityMCP.Editor.Handlers;

namespace UnityMCP.Editor.Tests
{
    [TestFixture]
    internal sealed class GpuMemoryTests
    {
        [Test]
        [UnityEngine.TestTools.UnityPlatform(RuntimePlatform.WindowsEditor)]
        public void ATextureOnTheCardIsCounted()
        {
            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11 && SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D12)
            {
                Assert.Ignore("Unity draws without Direct3D here.");
            }

            var before = GpuMemory.Read();

            if (before == null)
            {
                Assert.Ignore("Windows does not tell for this graphics card.");
            }

            // 256 MB, which stands out from what the Editor itself takes and frees meanwhile.
            var texture = new RenderTexture(8192, 8192, 0, RenderTextureFormat.ARGB32);

            try
            {
                texture.Create();
                Graphics.Blit(Texture2D.whiteTexture, texture);
                AsyncGPUReadback.Request(texture, 0, 0, 1, 0, 1, 0, 1).WaitForCompletion();

                var after = GpuMemory.Read().Value;

                Assert.That(after.UsedMB - before.Value.UsedMB, Is.InRange(200, 400));
                Assert.That(after.AllMB, Is.GreaterThanOrEqualTo(after.UsedMB * 0.9).And.LessThanOrEqualTo(after.SizeMB));
                Assert.That(after.SizeMB, Is.EqualTo(SystemInfo.graphicsMemorySize).Within(10).Percent);
                Assert.That(after.BudgetMB, Is.GreaterThan(0).And.LessThanOrEqualTo(SystemInfo.graphicsMemorySize * 1.1));
            }
            finally
            {
                texture.Release();
                Object.DestroyImmediate(texture);
            }
        }
    }
}
