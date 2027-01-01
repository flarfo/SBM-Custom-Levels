using UnityEngine;
using System.Collections.Generic;

namespace SBM_CustomLevels.Objects
{
    public class PistonDataContainer : MonoBehaviour
    {
        public List<Keyframe> keyframes = new List<Keyframe>();

        /// Hands keyframes to the piston. Value represents a fraction max travel, [0, 1].
        /// Replaces piston joint, so it follows current rotation and travel.
        public void Apply()
        {
            var platform = GetComponent<SBM.Objects.World5.PistonPlatform>();

            RebuildJoint(platform);

            platform.movement = keyframes.Count > 1;

            if (platform.movement)
            {
                platform.normalizedLengthVsTime = new AnimationCurve(keyframes.ToArray());
                platform.elapsed = 0;
            }

            Debug.Log($"[Editor] Piston ready, up: {transform.up}, travel: {platform.pistonMaxTravel}, " +
                $"moving: {platform.movement}, spring: {platform.useTargetSpring} {platform.pistonSpring}");
        }

        // A joint keeps the direction it was created with. Rotating the piston afterwards leaves it pulling the old
        // way, so replace it with a new one, which takes its direction from the current rotation.
        private static void RebuildJoint(SBM.Objects.World5.PistonPlatform platform)
        {
            Rigidbody body = platform.piston;

            body.transform.localRotation = Quaternion.identity;
            body.linearVelocity = Vector3.zero;
            body.angularVelocity = Vector3.zero;
            Physics.SyncTransforms();

            DestroyImmediate(platform.joint);

            // default axes are the ones the prefab uses
            ConfigurableJoint joint = body.gameObject.AddComponent<ConfigurableJoint>();
            joint.autoConfigureConnectedAnchor = false;
            joint.xMotion = ConfigurableJointMotion.Locked;
            joint.yMotion = ConfigurableJointMotion.Limited;
            joint.zMotion = ConfigurableJointMotion.Locked;
            joint.angularXMotion = ConfigurableJointMotion.Locked;
            joint.angularYMotion = ConfigurableJointMotion.Locked;
            joint.angularZMotion = ConfigurableJointMotion.Locked;

            platform.joint = joint;
            platform.SetupJoint();
        }
    }
}
