using System.Collections.Generic;
using Catobyte.Networking;
using SBM.Shared.Networking;
using UnityEngine;

namespace SBM_CustomLevels
{
    // Players can join without the mod, but their game only copes with what the game itself supports:
    // 2 player story co-op on default levels. Guests with the mod announce themselves to the host, and the
    // host keeps within those limits while any guest hasn't.
    class GuestCompatibility : MonoBehaviour
    {
        public const int MaxStoryPlayersWithUnmoddedGuest = 2;

        private const float HelloInterval = 1f;
        // how long a new guest has to announce itself before players are removed to make room for them
        private const float HelloTimeout = 5f;

        private static readonly HashSet<NetworkUserId> moddedGuests = new HashSet<NetworkUserId>();
        private static readonly Dictionary<NetworkUserId, float> unannouncedSince = new Dictionary<NetworkUserId, float>();

        private float nextCheckTime;

        public static void Reset()
        {
            moddedGuests.Clear();
            unannouncedSince.Clear();
        }

        public static void Remove(NetworkUserId id)
        {
            moddedGuests.Remove(id);
            unannouncedSince.Remove(id);
        }

        public static void OnHello(NetworkUserId id)
        {
            moddedGuests.Add(id);
            unannouncedSince.Remove(id);
        }

        // true if the host has a guest who, as far as it knows, doesn't have the mod
        public static bool HasUnmoddedGuest
        {
            get
            {
                if (!NetworkSystem.IsInSession || !NetworkSystem.IsHost || NetworkSystem.instance == null)
                {
                    return false;
                }

                foreach (var user in NetworkSystem.instance.users)
                {
                    if (NetworkSystem.UserIsRemote(user.id) && !moddedGuests.Contains(user.id))
                    {
                        return true;
                    }
                }

                return false;
            }
        }

        // checks whether a story level can be started, and says why if not
        public static bool AllowStoryLevel(bool customLevel)
        {
            if (!HasUnmoddedGuest)
            {
                return true;
            }

            if (customLevel)
            {
                NoticePopup.Show("All players need the mod for custom levels.");
                return false;
            }

            if (SBM.Shared.PlayerRoster.Profiles.Count > MaxStoryPlayersWithUnmoddedGuest)
            {
                NoticePopup.Show("All players needs the mod for 3+ players.");
                return false;
            }

            return true;
        }

        private void Update()
        {
            MultiplayerManager.RefreshCoopButtons();
            NoticePopup.Update();

            if (Time.unscaledTime < nextCheckTime)
            {
                return;
            }

            nextCheckTime = Time.unscaledTime + HelloInterval;

            if (!NetworkSystem.IsInSession || NetworkSystem.instance == null)
            {
                Reset();
                return;
            }

            if (!NetworkSystem.IsHost)
            {
                // sent repeatedly, since the channel is unreliable and the host may not be listening yet
                MultiplayerManager.SendHello();
                return;
            }

            // a guest can also join without going through the invite button
            if (MultiplayerManager.RemoveExtraPlayers(MultiplayerManager.MaxPlayers))
            {
                NoticePopup.Show(MultiplayerManager.ExtraPlayersRemovedMessage);
            }

            bool timedOut = false;

            foreach (var user in NetworkSystem.instance.users)
            {
                if (!NetworkSystem.UserIsRemote(user.id) || moddedGuests.Contains(user.id))
                {
                    continue;
                }

                if (!unannouncedSince.TryGetValue(user.id, out float since))
                {
                    unannouncedSince.Add(user.id, Time.unscaledTime);
                }
                else if (Time.unscaledTime - since >= HelloTimeout)
                {
                    timedOut = true;
                }
            }

            if (timedOut && MultiplayerManager.RemoveExtraPlayers(MaxStoryPlayersWithUnmoddedGuest))
            {
                NoticePopup.Show("A player without the mod joined.");
            }
        }
    }
}
