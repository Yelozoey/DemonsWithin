using UniGLTF;
using UniVRM10;
using UnityEngine;

namespace DemonsWithin.Editor
{
    public static class PreviewSpringBones
    {
        public static IVrm10SpringBoneRuntime Create(Vrm10Instance avatar)
        {
            var spring = new Vrm10FastSpringboneRuntimeStandalone();
            spring.InitializeAsync(avatar, new ImmediateCaller()).GetAwaiter().GetResult();
            if (!Application.isPlaying)
                spring.ReconstructSpringBone();
            return spring;
        }
    }
}
