using System;
using UnityEngine;

namespace KuruPlayer
{
    /// <summary>
    /// Data holder for a file row's long-press. AppUI drives timing itself
    /// (it synthesizes clicks rather than streaming pointer down/up), it just
    /// calls <see cref="OnLongPress"/> after <see cref="HoldTime"/> seconds.
    /// </summary>
    public sealed class LongPressTrigger : MonoBehaviour
    {
        public float HoldTime = 0.75f;
        public Action OnLongPress;
    }
}
