using System;
using UnityEngine;

namespace BreakoutOutlines
{
    public class Runner : MonoBehaviour
    {
        public Runner(IntPtr pointer) : base(pointer) { }

        public void Update() => Plugin.Instance?.Update();

        public void OnDestroy() => Plugin.Instance?.OnDestroy();
    }
}
