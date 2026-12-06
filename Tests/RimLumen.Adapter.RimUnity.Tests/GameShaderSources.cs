using System.IO;
using Waylith.Assets;
using Waylith.Rendering;

namespace RimLumen.Adapter.RimUnity.Tests;

internal static class GameShaderSources
{
    private static AssetPack? gameAssetPack;

    internal static void Register(string gameRoot)
    {
        string assetsZip = Path.Combine(gameRoot, "Assets.zip");
        if (File.Exists(assetsZip))
        {
            gameAssetPack ??= AssetPack.TryOpen(assetsZip);
            if (gameAssetPack is not null)
                ShaderSourceLoader.UseAssetPack(gameAssetPack, "Rendering/Shaders");
        }
        string looseShaders = Path.Combine(gameRoot, "Rendering", "Shaders");
        if (Directory.Exists(looseShaders))
            ShaderSourceLoader.RegisterShaderSourceDirectory(looseShaders);
    }
}
