using System.Linq;
using SBM.Shared.Networking;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using SceneSystem = SBM.Shared.SceneSystem;
using UITransitioner = SBM.UI.Utilities.Transitioner.UITransitioner;
using UIFocusable = SBM.UI.Utilities.Focus.UIFocusable;
using UIColorTarget = SBM.UI.Utilities.Color.UIColorTarget;
using UIColorTargetGroup = SBM.UI.Utilities.Color.UIColorTargetGroup;
using static SBM_CustomLevels.Extensions.Extensions;

namespace SBM_CustomLevels
{
    // A message with an OK button, made from a copy of the menu's network error pop-up.
    // Messages raised outside the menu are shown once it is back.
    static class NoticePopup
    {
        // lets the menu finish moving focus around before the pop-up takes it
        private const float ShowDelay = 0.25f;

        private static UITransitioner popup;
        private static UIFocusable okButton;
        private static UIFocusable previousFocus;
        private static Color defaultColor;

        private static string pendingMessage;
        private static float pendingTime;
        private static bool isOpen;
        private static bool pendingIsOnline;
        private static bool openIsOnline;

        public static void Show(string message)
        {
            Debug.Log("[SBM Custom Levels] " + message);

            pendingMessage = message;
            pendingIsOnline = NetworkSystem.IsInSession;
            pendingTime = Time.unscaledTime + ShowDelay;
        }

        public static void Update()
        {
            if (isOpen)
            {
                // the menu was unloaded, or the session the message is about has ended
                if (!popup)
                {
                    isOpen = false;
                }
                else if (openIsOnline && !NetworkSystem.IsInSession)
                {
                    Close(false);
                }
                else if (UIFocusable.FocusedObject != okButton)
                {
                    okButton.Focus();
                }
            }

            if (pendingMessage == null || Time.unscaledTime < pendingTime)
            {
                return;
            }

            if (pendingIsOnline && !NetworkSystem.IsInSession)
            {
                pendingMessage = null;
                return;
            }

            if (SceneSystem.Loading || SceneSystem.CurrentScene.name != "Menu" || (!popup && !Create()))
            {
                return;
            }

            if (!isOpen)
            {
                previousFocus = UIFocusable.FocusedObject;
            }

            popup.GetComponentInChildren<Text>(true).text = pendingMessage;
            pendingMessage = null;
            openIsOnline = pendingIsOnline;

            popup.gameObject.SetActive(true);
            popup.transform.SetAsLastSibling();

            if (!isOpen)
            {
                MatchMenuColor();
                // the same way the game's own error screen comes and goes
                popup.Transition_In_From_Top();
                isOpen = true;
            }

            okButton.Focus();
        }

        private static void Close(bool restoreFocus)
        {
            isOpen = false;
            popup.Transition_Out_To_Bottom();

            UIFocusable.ReleaseFocusedObject();

            if (restoreFocus && previousFocus && previousFocus.gameObject.activeInHierarchy)
            {
                previousFocus.Focus();
            }
        }

        // The story menu takes on the selected world's color, but the game leaves its error screen out of that.
        // The world can't be changed while the pop-up is open, so setting this as it opens is enough.
        private static void MatchMenuColor()
        {
            Color color = defaultColor;

            if (SBM.Shared.GameMode.Current == SBM.Shared.GameModeType.Story
                || SBM.Shared.GameMode.Current == SBM.Shared.GameModeType.CoopStory)
            {
                UIColorTargetGroup worldColors = FindInactiveGameObject<UIColorTargetGroup>("World Selector");
                UIColorTarget colored = worldColors ? worldColors.group.OfType<UIColorTarget>().FirstOrDefault(target => target) : null;

                if (colored)
                {
                    color = colored.targetColor;
                }
            }

            foreach (UIColorTarget target in popup.GetComponentsInChildren<UIColorTarget>(true))
            {
                target.SetColorImmediate(color);
            }
        }

        private static bool Create()
        {
            GameObject original = FindInactiveGameObject("Screen_Network_Error");

            if (!original)
            {
                return false;
            }

            // copied under a disabled parent, so that parts can be removed before the copy wakes up
            GameObject holder = new GameObject();
            holder.SetActive(false);

            GameObject copy = GameObject.Instantiate(original, holder.transform);
            copy.name = "Screen_ModNotice";

            Object.DestroyImmediate(copy.GetComponent<SBM.UI.MainMenu.UINetworkError>());

            // the game adds a touch control to a button as it wakes up, and fails if the copy already has one
            foreach (Component component in copy.GetComponentsInChildren<Component>(true))
            {
                if (component && component.GetType().Name == "TouchButton")
                {
                    Object.DestroyImmediate(component);
                }
            }

            // stop the message being replaced with the error screen's own text
            Text message = copy.GetComponentInChildren<Text>(true);

            foreach (Component component in message.GetComponents<Component>())
            {
                if (component.GetType().Name == "GameObjectLocalizer")
                {
                    Object.DestroyImmediate(component);
                }
            }

            // the original's actions leave the session and the screen
            foreach (UITransitioner transitioner in copy.GetComponentsInChildren<UITransitioner>(true))
            {
                transitioner.onTransition_InStart = new UnityEvent();
                transitioner.onTransition_InEnd = new UnityEvent();
                transitioner.onTransition_OutStart = new UnityEvent();
                transitioner.onTransition_OutEnd = new UnityEvent();
            }

            foreach (UIFocusable focusable in copy.GetComponentsInChildren<UIFocusable>(true))
            {
                focusable.onFocused = new UnityEvent();
                focusable.onFocusLost = new UnityEvent();
                focusable.onSubmitSuccess = new UnityEvent();
                focusable.onCancel = new UnityEvent();
                focusable.passCancelToParent = false;
                focusable.navTargetUp = null;
                focusable.navTargetDown = null;
                focusable.navTargetLeft = null;
                focusable.navTargetRight = null;

                if (focusable.gameObject != copy)
                {
                    okButton = focusable;
                }
            }

            okButton.onSubmitSuccess.AddListener(delegate { Close(true); });
            okButton.onCancel.AddListener(delegate { Close(true); });

            copy.transform.SetParent(original.transform.parent, false);
            GameObject.Destroy(holder);

            popup = copy.GetComponent<UITransitioner>();
            defaultColor = okButton.GetComponent<UIColorTarget>().targetColor;

            return true;
        }
    }
}
