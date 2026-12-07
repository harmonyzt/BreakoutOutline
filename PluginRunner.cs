using UnityEngine;

namespace BreakoutOutlines
{
    public class Runner : MonoBehaviour
    {
        public void Update() => Plugin.Instance?.Update();

        public void OnDestroy() => Plugin.Instance?.OnDestroy();
    }
}
