using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;
using UnityEngine;

namespace BreakoutOutlines
{
    public static class AssetBundleExtensions
    {
        public static T LoadAsset<T>(this AssetBundle bundle, string path) where T : Il2CppObjectBase
        {
            var asset = bundle.LoadAsset(path, Il2CppType.Of<T>());
            
            return asset == null ? null : asset.TryCast<T>();
        }
    }
}
