using UnityEngine;
using System.Collections.Generic;
using SBM_CustomLevels.Editor;
using SBM_CustomLevels.ObjectWrappers;

namespace SBM_CustomLevels.Objects
{
    public class WaterDataContainer : MonoBehaviour
    {
        public float width = 0;
        public float height = 0;

        public bool w5 = false;

        public List<Keyframe> keyframes = new List<Keyframe>();

        public List<Renderer> hiddenRenderers = new List<Renderer>();
        public List<Collider> hiddenColliders = new List<Collider>();

        // Swaps editor FakeWater for actual physics water.
        public void StartTest()
        {
            EndTest();

            if (width <= 0 || height <= 0)
            {
                Debug.LogWarning($"[Editor] {name} has no size ({width} x {height}), so it can't be tested");
                return;
            }

            GameObject water = EditorManager.CreateWater(new WaterObject(gameObject));
            water.AddComponent<TestWater>().source = this;
            water.transform.parent = transform.parent;

            // other objects can be parented to this one, and stay visible
            EditorSelectable selectable = GetComponent<EditorSelectable>();

            foreach (Renderer renderer in GetComponentsInChildren<Renderer>())
            {
                if (renderer.enabled && renderer.GetComponentInParent<EditorSelectable>() == selectable)
                {
                    renderer.enabled = false;
                    hiddenRenderers.Add(renderer);
                }
            }

            foreach (Collider collider in GetComponentsInChildren<Collider>())
            {
                if (collider.enabled && collider.GetComponentInParent<EditorSelectable>() == selectable)
                {
                    collider.enabled = false;
                    hiddenColliders.Add(collider);
                }
            }
        }

        /// <summary>
        /// Shows the preview again and removes its real water.
        /// </summary>
        public void EndTest()
        {
            foreach (TestWater water in FindObjectsOfType<TestWater>(true))
            {
                if (water.source == this)
                {
                    Destroy(water.gameObject);
                }
            }

            foreach (Renderer renderer in hiddenRenderers)
            {
                if (renderer)
                {
                    renderer.enabled = true;
                }
            }

            foreach (Collider collider in hiddenColliders)
            {
                if (collider)
                {
                    collider.enabled = true;
                }
            }

            hiddenRenderers.Clear();
            hiddenColliders.Clear();
        }

        // deleted during a test
        private void OnDisable()
        {
            EndTest();
        }
    }

    /// Marks real water that only exists while testing in the editor.
    public class TestWater : MonoBehaviour
    {
        public WaterDataContainer source;
    }
}
