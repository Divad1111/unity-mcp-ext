using System;
using System.Linq;
using UnityEngine.LowLevel;
using UnityEngine.PlayerLoop;

namespace PerformanceMCP
{
    public static class FrameSyncPlayerLoop
    {
        public static bool IsInstalled => PlayerLoop.GetCurrentPlayerLoop().subSystemList?.Any(g => g.subSystemList?.Any(s => s.type == typeof(FrameSyncPlayerLoop)) == true) == true;
        public static void Install()
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            Remove();
            var loop = PlayerLoop.GetCurrentPlayerLoop();
            for (int i = 0; i < loop.subSystemList.Length; i++)
            {
                if (loop.subSystemList[i].type != typeof(PostLateUpdate)) continue;
                var group = loop.subSystemList[i];
                var children = group.subSystemList.ToList();
                children.Add(new PlayerLoopSystem { type = typeof(FrameSyncPlayerLoop), updateDelegate = () => FrameSyncMarker.Emit() });
                group.subSystemList = children.ToArray(); loop.subSystemList[i] = group;
                PlayerLoop.SetPlayerLoop(loop); return;
            }
#endif
        }
        public static void Remove()
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            var loop = PlayerLoop.GetCurrentPlayerLoop();
            if (loop.subSystemList == null) return;
            for (int i = 0; i < loop.subSystemList.Length; i++)
            {
                var group = loop.subSystemList[i];
                if (group.subSystemList == null) continue;
                group.subSystemList = group.subSystemList.Where(s => s.type != typeof(FrameSyncPlayerLoop)).ToArray();
                loop.subSystemList[i] = group;
            }
            PlayerLoop.SetPlayerLoop(loop);
#endif
        }
    }
}
