using UnityEngine;

namespace DemonsWithin
{
    // Sample after camera, Animancer, VRM spring bones and foot placement.
    [DefaultExecutionOrder(10000)]
    internal sealed class DuelFilmSampler : MonoBehaviour
    {
        internal DuelArena arena;
        private void LateUpdate()
        {
            if (arena != null && arena.isActiveAndEnabled) arena.RenderFilm();
        }
    }
}
