using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using Catobyte.Networking;
using Catobyte.Networking.Physics;
using SBM.Shared.Networking;
using SBM.UI;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;
using UITransitioner = SBM.UI.Utilities.Transitioner.UITransitioner;
using UIFocusable = SBM.UI.Utilities.Focus.UIFocusable;
using static SBM_CustomLevels.Extensions.Extensions;

namespace SBM_CustomLevels
{
    [HarmonyPatch]
    static class MultiplayerManager
    {
        private static Dictionary<ushort, DateTime> timeOfLastRemoteDataByAgentId = new Dictionary<ushort, DateTime>();

        private static UIFocusable onlineInviteButton;
        private static UIFocusable localInviteButton;

        private static List<GameObject> connectedPlayerUIs = new List<GameObject>();

        public const int MaxPlayers = 4;
        private const string FullMessage = "There is only room for 4 players.";
        public const string ExtraPlayersRemovedMessage = "Extra local players were removed: there is only room for 4 players.";
        private static ModMessage outgoing;
        private static readonly LevelAssembler assembler = new LevelAssembler();

        // The game numbers its channels in the order they are registered, so registering one for the mod would shift
        // them and unmodded players could not connect. Use a fixed number far above the game's instead; unmodded
        // games ignore packets on channels they don't listen to.
        private static readonly NetworkChannel CustomChannel = (byte)200;

        #region Receive
        // create new packet receiver so mod specific data can be sent between client and server.
        [HarmonyPatch(typeof(NetworkSystem), "OnNetworkSession_MemberJoined")]
        [HarmonyPrefix]
        static void UpdatePacketReceivers(NetworkSystem __instance, Catobyte.Networking.NetworkUserId memberId)
        {
            bool userIsLocal = Network.Service.UserIsLocal(memberId);

            if (userIsLocal)
            {
                return;
            }
            else
            {
                // clear existing player roster, since it is updated again in ConfigureCoopPlayersForNetworkPlay
                // OverrideCoopPlayerProfileCount();
                // Debug.Log($"OnNetworkSession_MemberJoined {Network.Service.GetUsernameById(memberId)}");
                // false: every message counts, where true would only pass on the last one of each frame
                Network.Session.SubscribeToReceive<ModMessage>(memberId, CustomChannel, new OnDataReceived(OnReceivedModMessage), false);
            }
        }

        private static void OnReceivedModMessage(NetworkUserId id, TickNumber tickNumber, NetworkData data)
        {
            if (NetworkSystem.instance == null || NetworkSystem.instance.GetUserById(id) == null)
            {
                return;
            }

            ModMessage message = (ModMessage)data;

            if (message.version != ModMessage.ProtocolVersion)
            {
                return;
            }

            if (NetworkSystem.IsHost)
            {
                if (message.kind == ModMessage.Kind.Hello)
                {
                    GuestCompatibility.OnHello(id);
                }

                return;
            }

            // only the host picks levels, and other guests' announcements are for the host
            if (id != Network.Session.HostId)
            {
                return;
            }

            if (message.kind == ModMessage.Kind.ReturnToMenu)
            {
                if (LevelManager.InLevel)
                {
                    SBM.Shared.SceneSystem.LoadScene("Menu");
                }
            }
            else if (message.kind == ModMessage.Kind.Level)
            {
                byte[] levelData = assembler.Add(message);

                if (levelData != null)
                {
                    LoadReceivedLevel(levelData);
                }
            }
        }

        private static void LoadReceivedLevel(byte[] levelData)
        {
            try
            {
                LevelPackage package = LevelPackage.Unpack(levelData);

                Debug.Log($"[SBM Custom Levels] Received {package.levelType} level from host: {package.worldName}, level {package.levelNumber} ({levelData.Length} bytes)");

                LevelManager.instance.BeginLoadReceivedLevel(package);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                LevelManager.loading = false;
                NoticePopup.Show("The host's level could not be loaded.");

                if (LevelManager.InLevel)
                {
                    SBM.Shared.SceneSystem.LoadScene("Menu");
                }
            }
        }

        #endregion

        #region Send

        // level sent by OnSceneStateDoesNotMatchRemoteUser (i think ?) which is called by OnRemoteUserSceneStateConflict

        // GameManagerStory needs to start round!
        // NetworkSystem.SceneIsSyncedWithRemoteUsers is FALSE! GameManager yields null until this is TRUE!

        // sends a level to every guest, returns false if it can't be sent
        public static bool SendLevel(LevelPackage package)
        {
            if (!Network.Session.Exists)
            {
                return true;
            }

            byte[] data = package.Pack();

            if (data == null)
            {
                NoticePopup.Show("This level is too big to play online.");
                return false;
            }

            int partCount = (data.Length + ModMessage.MaxPartBytes - 1) / ModMessage.MaxPartBytes;

            Debug.Log($"[SBM Custom Levels] Sending {package.levelType} level: {package.worldName}, level {package.levelNumber} ({data.Length} bytes)");

            for (int i = 0; i < partCount; i++)
            {
                int start = i * ModMessage.MaxPartBytes;

                ModMessage message = NewMessage(ModMessage.Kind.Level);
                message.part = (ushort)i;
                message.partCount = (ushort)partCount;
                message.length = (ushort)Math.Min(ModMessage.MaxPartBytes, data.Length - start);
                message.bytes = new byte[message.length];
                Array.Copy(data, start, message.bytes, 0, message.length);

                SendToOthers(message, SendType.Reliable);
            }

            return true;
        }

        public static void SendReturnToMenu()
        {
            SendToOthers(NewMessage(ModMessage.Kind.ReturnToMenu), SendType.Reliable);
        }

        public static void SendHello()
        {
            SendToOthers(NewMessage(ModMessage.Kind.Hello), SendType.Unreliable);
        }

        private static ModMessage NewMessage(ModMessage.Kind kind)
        {
            if (!outgoing)
            {
                outgoing = ScriptableObject.CreateInstance<ModMessage>();
                outgoing.version = ModMessage.ProtocolVersion;
            }

            outgoing.kind = kind;

            return outgoing;
        }

        // Sends to everyone else in the session. Session.SendToAll would work out whether to send reliably from the
        // channel's registration, and this channel can't be registered.
        private static void SendToOthers(ModMessage message, SendType sendType)
        {
            if (!Network.Session.Exists)
            {
                return;
            }

            SessionBase session = SessionBase.Instance;
            session.WriteToPacketSender(message, CustomChannel);

            foreach (SessionMember member in session.members)
            {
                if (member.IsRemote)
                {
                    session.packetSender.Send(member.Id, sendType);
                }
            }
        }

        // adding players is up to the host, so the co-op buttons are only shown to whoever can use them
        private static bool CanManagePlayers
        {
            get { return !NetworkSystem.IsInSession || NetworkSystem.IsHost; }
        }

        public static void RefreshCoopButtons()
        {
            if (!onlineInviteButton || !localInviteButton)
            {
                return;
            }

            bool show = SBM.Shared.GameMode.Current == SBM.Shared.GameModeType.CoopStory && CanManagePlayers;

            if (onlineInviteButton.gameObject.activeSelf != show)
            {
                onlineInviteButton.gameObject.SetActive(show);
            }

            if (localInviteButton.gameObject.activeSelf != show)
            {
                localInviteButton.gameObject.SetActive(show);
            }
        }

        #endregion

        #region Patches

        // adjust steam maxplayers to always be 4 instead of 2
        [HarmonyPatch(typeof(NetworkSystem), "HostSession")]
        [HarmonyPrefix]
        static void IncreaseMaxPlayers(ref int maxPlayers, SessionAccess access)
        {
            timeOfLastRemoteDataByAgentId.Clear();
            GuestCompatibility.Reset();
            maxPlayers = 4;
        }

        private static bool ShouldSnapRemoteAuthDecs(Catobyte.Networking.Physics.Authority.NetworkAgent agent, TickNumber tickNumber)
        {
            bool snap = false;

            if (tickNumber > agent.RemoteTickNumber)
            {
                DateTime now = DateTime.Now;

                if (timeOfLastRemoteDataByAgentId.TryGetValue(agent.Id, out DateTime lastRemoteDataTime))
                {
                    if ((now - lastRemoteDataTime).TotalMilliseconds > 500.0)
                    {
                        snap = true;
                    }

                    timeOfLastRemoteDataByAgentId[agent.Id] = now;
                }
                else
                {
                    timeOfLastRemoteDataByAgentId.Add(agent.Id, now);
                }
            }

            return snap;
        }

        [HarmonyPatch(typeof(NetworkSystem), "OnNetworkSession_MemberLeft")]
        [HarmonyPostfix]
        static void UpdateOnPlayerLeft(NetworkSystem __instance, NetworkUserId memberId)
        {
            GuestCompatibility.Remove(memberId);

            if (!NetworkSystem.IsInSession)
            {
                return;
            }

            NetworkUser userById = __instance.GetUserById(memberId);

            for (int i = 0; i < __instance.users.Count; i++)
            {
                if (userById == __instance.localUser)
                {
                    continue;
                }

                if (userById == __instance.users[i] && i != 1) // dont delete original ui
                {
                    GameObject.Destroy(connectedPlayerUIs[i - 1]);
                    connectedPlayerUIs.RemoveAt(i - 1);
                }
            }

            onlineInviteButton.gameObject.GetComponentInChildren<Text>().text = "Online: " + NetworkSystem.RemoteUserCount;
        }

        [HarmonyPatch(typeof(SBM.UI.MainMenu.StoryMode.UIStoryNetworkInvite), "BeginInvitation")]
        [HarmonyPrefix]
        static bool PreventHostSessionIfExists()
        {
            Debug.Log("Attempted to host session... returned: " + !NetworkSystem.IsInSession);

            return !NetworkSystem.IsInSession;
        }

        [HarmonyPatch(typeof(SBM.UI.Components.UIGameModeSetter), "SetGameMode_CoopStory")]
        [HarmonyPrefix]
        static void UpdateOnlineInviteButtonCoop()
        {
            onlineInviteButton.gameObject.SetActive(CanManagePlayers);
            localInviteButton.gameObject.SetActive(CanManagePlayers);

            onlineInviteButton.gameObject.GetComponentInChildren<Text>().text = "Online: " + 0;
            localInviteButton.gameObject.GetComponentInChildren<Text>().text = "Local: " + 2;
        }

        [HarmonyPatch(typeof(SBM.UI.Components.UIGameModeSetter), "SetGameMode_Story")]
        [HarmonyPrefix]
        static void UpdateOnlineInviteButtonStory()
        {
            onlineInviteButton.gameObject.SetActive(false);
            localInviteButton.gameObject.SetActive(false);
        }

        // non-specifically patch UIWorld5Model awake since it is at the same time as UIWorldSelector creation
        // allow the invite UI to properly invite more than 1 person
        [HarmonyPatch(typeof(SBM.UI.MainMenu.StoryMode.UIWorld5Model), "Awake")]
        [HarmonyPostfix]
        internal static void UpdateInviteUI()
        {
            // already set up for this menu
            if (onlineInviteButton)
            {
                return;
            }

            // Networked Multiplayer Overrides
            Transform uiParent = GameObject.Find("Screen_StoryMode").transform;

            var inviteButton = uiParent.Find("UI_Bars/UI_Bar_Bottom/Networking/Network_Offline/Button_Invite").GetComponent<UIFocusable>();
            // re-parent invite button so that it is not deactivated on load and can thus be pressed again for more invitations

            GameObject.Destroy(inviteButton.gameObject.GetComponentInChildren<UnityEngine.Localization.PropertyVariants.GameObjectLocalizer>());
            GameObject.Destroy(inviteButton.gameObject.GetComponentInChildren<UnityEngine.Localization.Components.LocalizeStringEvent>());

            var onlineText = inviteButton.gameObject.GetComponentInChildren<Text>();
            onlineText.text = "Online: " + NetworkSystem.RemoteUserCount;

            inviteButton.transform.SetParent(inviteButton.transform.parent.parent);
            inviteButton.transform.localPosition = new Vector3(inviteButton.transform.localPosition.x, inviteButton.transform.localPosition.y + 15, inviteButton.transform.localPosition.z);
            inviteButton.transform.localScale = 0.75f * inviteButton.transform.localScale;

            inviteButton.onSubmitSuccess = new UnityEngine.Events.UnityEvent();
            inviteButton.onSubmitSuccess.AddListener(delegate
            {
                if (CanManagePlayers && PlayerTotal >= MaxPlayers)
                {
                    NoticePopup.Show(FullMessage);
                    return;
                }

                if (!NetworkSystem.IsInSession)
                {
                    var networkPanel = uiParent.Find("Panel_NetworkInvite").GetComponent<UITransitioner>();
                    networkPanel.Transition_In_From_Top();

                    return;
                }

                if (NetworkSystem.IsHost)
                {
                    if (GuestCompatibility.HasUnmoddedGuest)
                    {
                        NoticePopup.Show("A player without the mod is connected. Only 2 players can play unless everyone has the mod.");
                        return;
                    }

                    if (NetworkSystem.UserCount > 1)
                    {
                        var networkPanel = uiParent.Find("Panel_NetworkInvite").GetComponent<UITransitioner>();

                        networkPanel.Transition_Out_To_Top();
                        GameObject.Find("World Selector").GetComponent<UIFocusable>().Focus();
                        NetworkSystem.InviteViaServiceOverlay(delegate { });
                    }
                }
            });

            onlineInviteButton = inviteButton;

            // The game adds a touch control to a button as it wakes up, and fails if the copy already has one.
            // Copy under a disabled parent, so the control can be removed before the copy wakes up.
            GameObject holder = new GameObject();
            holder.SetActive(false);

            localInviteButton = GameObject.Instantiate(inviteButton, holder.transform);

            Component touchButton = localInviteButton.GetComponent("TouchButton");

            if (touchButton)
            {
                GameObject.DestroyImmediate(touchButton);
            }

            localInviteButton.transform.SetParent(inviteButton.transform.parent, false);
            GameObject.Destroy(holder);

            GameObject.Destroy(localInviteButton.gameObject.GetComponentInChildren<UnityEngine.Localization.PropertyVariants.GameObjectLocalizer>());
            GameObject.Destroy(localInviteButton.gameObject.GetComponentInChildren<UnityEngine.Localization.Components.LocalizeStringEvent>());

            var localText = localInviteButton.gameObject.GetComponentInChildren<Text>();
            localText.text = "Local: " + SBM.Shared.PlayerRoster.LocalPlayerCount;
            localInviteButton.transform.localPosition = new Vector3(localInviteButton.transform.localPosition.x, localInviteButton.transform.localPosition.y - 15, localInviteButton.transform.localPosition.z);

            inviteButton.navTargetDown = localInviteButton;
            localInviteButton.navTargetUp = inviteButton;

            // make button color update with world
            var colorGroup = FindInactiveGameObject<SBM.UI.Utilities.Color.UIColorTargetGroup>("World Selector");
            colorGroup.group = colorGroup.group.Append(localInviteButton.GetComponent<SBM.UI.Utilities.Color.UIColorTarget>()).ToArray();

            localInviteButton.onSubmitSuccess = new UnityEngine.Events.UnityEvent();
            localInviteButton.onSubmitSuccess.AddListener(delegate
            {
                if (!CanManagePlayers)
                {
                    return;
                }

                // Register next controller
                int userCount = PlayerTotal;
                if (userCount >= MaxPlayers)
                {
                    NoticePopup.Show(FullMessage);
                    return;
                }

                if (GuestCompatibility.HasUnmoddedGuest && userCount >= GuestCompatibility.MaxStoryPlayersWithUnmoddedGuest)
                {
                    NoticePopup.Show("A player without the mod is connected. Only 2 players can play unless everyone has the mod.");
                    return;
                }

                SBM.Shared.PlayerRoster.RegisterLocalPlayer(userCount + 1, userCount);
                AssignHostAccountToLocalPlayers();
                localText.text = "Local: " + SBM.Shared.PlayerRoster.LocalPlayerCount;
                Debug.Log("Network User Count: " + userCount);
                // OverrideCoopPlayerProfileCount();
            });

            localInviteButton.passCancelToParent = false;
            localInviteButton.onCancel = new UnityEngine.Events.UnityEvent();
            localInviteButton.onCancel.AddListener(delegate
            {
                if (CanManagePlayers && SBM.Shared.PlayerRoster.LocalPlayerCount > 1)
                {
                    RemoveLastLocalPlayer();
                    localText.text = "Local: " + SBM.Shared.PlayerRoster.LocalPlayerCount;
                }
            });

            // Picking a mode on the main menu shows or hides these, but returning from a level skips the main menu.
            RefreshCoopButtons();

            var networkInvite = uiParent.Find("Panel_NetworkInvite").GetComponent<SBM.UI.MainMenu.StoryMode.UIStoryNetworkInvite>();
            var networkOnlineUI = uiParent.Find("UI_Bars/UI_Bar_Bottom/Networking/Network_Online").GetComponent<UITransitioner>();

            for (int i = 1; i < NetworkSystem.UserCount; i++)
            {
                if (i == 1)
                {
                    connectedPlayerUIs.Clear();
                    networkOnlineUI.Transition_Out_To_Top();
                    networkOnlineUI.anchoredPosWhenShown = new Vector3(125, 0);
                    networkOnlineUI.Transition_In_From_Bottom();
                    networkOnlineUI.transform.Find("RemotePlayerIcon").GetComponent<SBM.UI.Components.PlayerIcon.UIRemotePlayerIcon>().PlayerNumber = 1;
                    continue;
                }

                var networkGO = GameObject.Instantiate(networkOnlineUI, networkOnlineUI.transform.parent);
                connectedPlayerUIs.Add(networkGO.gameObject);
                networkGO.anchoredPosWhenShown = new Vector3(125 + i * 100, 0);
                networkGO.Transition_In_From_Bottom();
                var playerIcon = networkGO.transform.Find("RemotePlayerIcon").GetComponent<SBM.UI.Components.PlayerIcon.UIRemotePlayerIcon>();
                playerIcon.PlayerNumber = i + 1;
                playerIcon.Refresh();
            }

            networkInvite.onInviteSuccess = new UnityEngine.Events.UnityEvent();
            networkInvite.onInviteSuccess.AddListener(delegate
            {
                if (!NetworkSystem.IsHost)
                {
                    return;
                }

                onlineInviteButton.gameObject.GetComponentInChildren<Text>().text = "Online: " + NetworkSystem.RemoteUserCount;

                networkInvite.GetComponent<UITransitioner>().Transition_Out_To_Top();

                if (NetworkSystem.UserCount <= 2) 
                { 
                    connectedPlayerUIs.Clear();
                    networkOnlineUI.anchoredPosWhenShown = new Vector3(125, 0);
                    networkOnlineUI.Transition_In_From_Bottom();
                    networkOnlineUI.transform.Find("RemotePlayerIcon").GetComponent<SBM.UI.Components.PlayerIcon.UIRemotePlayerIcon>().PlayerNumber = NetworkSystem.UserCount;
                }
                else
                {
                    // duplicate Network_Online UI
                    var networkGO = GameObject.Instantiate(networkOnlineUI, networkOnlineUI.transform.parent);
                    connectedPlayerUIs.Add(networkGO.gameObject);
                    networkGO.anchoredPosWhenShown = new Vector3(125 + NetworkSystem.UserCount * 100, 0);
                    networkGO.Transition_In_From_Bottom();
                    var playerIcon = networkGO.transform.Find("RemotePlayerIcon").GetComponent<SBM.UI.Components.PlayerIcon.UIRemotePlayerIcon>();
                    playerIcon.RemoteUserIndex = NetworkSystem.RemoteUserCount - 1;
                    playerIcon.Refresh();
                }

                GameObject.FindObjectOfType<SBM.UI.MainMenu.StoryMode.UIWorldSelector>().GetComponent<UIFocusable>().Focus();
                GameObject.FindObjectOfType<SBM.UI.Components.UIPlayerRoster>().ConfigureCoopPlayersForNetworkPlay();
            });
        }

        // player numbers are shared with remote players, so the last local player's isn't the local player count
        private static void RemoveLastLocalPlayer()
        {
            var last = SBM.Shared.PlayerRoster.Profiles.Where(p => p.IsLocal).OrderBy(p => p.PlayerNumber).LastOrDefault();

            if (last != null)
            {
                SBM.Shared.PlayerRoster.Deregister(last.PlayerNumber);
            }
        }

        // counts guests who aren't in the roster yet
        private static int PlayerTotal
        {
            get
            {
                int remote = NetworkSystem.IsInSession ? NetworkSystem.RemoteUserCount : 0;

                return SBM.Shared.PlayerRoster.LocalPlayerCount + remote;
            }
        }

        private static void RefreshLocalButtonText()
        {
            if (localInviteButton)
            {
                localInviteButton.gameObject.GetComponentInChildren<Text>().text = "Local: " + SBM.Shared.PlayerRoster.LocalPlayerCount;
            }
        }

        // removes local players until no more than the given number are playing, returns true if any were removed
        public static bool RemoveExtraPlayers(int maxPlayers)
        {
            // only from the co-op menu, not during a level
            if (LevelManager.InLevel || SBM.Shared.SceneSystem.CurrentScene.name != "Menu"
                || SBM.Shared.GameMode.Current != SBM.Shared.GameModeType.CoopStory)
            {
                return false;
            }

            bool removed = false;

            while (PlayerTotal > maxPlayers && SBM.Shared.PlayerRoster.LocalPlayerCount > 1)
            {
                RemoveLastLocalPlayer();
                removed = true;
            }

            if (removed)
            {
                // renumber the remaining players
                var roster = GameObject.FindObjectOfType<SBM.UI.Components.UIPlayerRoster>();

                if (roster)
                {
                    roster.ConfigureCoopPlayersForNetworkPlay();
                }

                RefreshLocalButtonText();
            }

            return removed;
        }

        // Other machines work out whose data moves which player by account ID, so the host's local players need the
        // host's. Players registered during a session start without one.
        private static void AssignHostAccountToLocalPlayers()
        {
            if (!NetworkSystem.IsInSession || !NetworkSystem.IsHost)
            {
                return;
            }

            foreach (var profile in SBM.Shared.PlayerRoster.Profiles)
            {
                if (profile.IsLocal)
                {
                    profile.Overwrite(profile.LocalPlayerIndex, profile.InputDeviceIndex, profile.Team,
                        NetworkSystem.LocalUserId, true, NetworkSystem.LocalUsername);
                }
            }
        }

        // loop through ALL players instead of just first 2 for coop
        [HarmonyPatch(typeof(SBM.UI.Components.UIPlayerRoster), "ConfigureCoopPlayersForNetworkPlay")]
        [HarmonyPrefix]
        public static bool OverrideCoopPlayerProfileCount(SBM.UI.Components.UIPlayerRoster __instance)
        {
            int localPlayerCount = SBM.Shared.PlayerRoster.LocalPlayerCount;
            SBM.Shared.PlayerRoster.Clear();

            // guests take priority over extra local players, since they have already joined
            if (NetworkSystem.IsInSession && NetworkSystem.IsHost)
            {
                int room = Math.Max(1, MaxPlayers - NetworkSystem.RemoteUserCount);

                if (localPlayerCount > room)
                {
                    localPlayerCount = room;
                    NoticePopup.Show(ExtraPlayersRemovedMessage);
                }
            }

            // Register local players
            for (int i = 0; i < localPlayerCount; i++)
            {
                __instance.RegisterNextAvailablePlayerToInputDevice(i);
            }

            AssignHostAccountToLocalPlayers();
            RefreshLocalButtonText();

            if (!NetworkSystem.IsInSession || !NetworkSystem.IsHost)
            {
                return false;
            }

            var remoteUsers = NetworkSystem.instance.users.Where(u => NetworkSystem.UserIsRemote(u.id)).ToList();

            // Register remote players
            for (int i = 0; i < remoteUsers.Count() && SBM.Shared.PlayerRoster.GetNextAvailablePlayerNumber() > 0; i++)
            {
                __instance.RegisterNextAvailablePlayerToRemoteNetworkUser(i);
            }

            Debug.Log(
                $"Users={NetworkSystem.UserCount}, " +
                $"Remotes={NetworkSystem.RemoteUserCount}, " +
                $"Players={SBM.Shared.Player.Count}, " +
                $"Roster={SBM.Shared.PlayerRoster.Profiles.Count}"
            );

            return false;
        }

        // ensure that gamemanager properly spawns all players, regardless of actual player spawn count
        [HarmonyPatch(typeof(SBM.Shared.GameManager), "RespawnAllPlayers")]
        [HarmonyPrefix]
        static bool OverridePlayerRespawn(SBM.Shared.GameManager __instance)
        {
            for (int i = 0; i < SBM.Shared.Player.Count; i++)
            {
                SBM.Shared.Player.GetByIndex(i).SetVisible(false);
            }

            // GameManager.ReorderSpawnPoints(List<Vector3> output) *NON-OVERRIDE*
            __instance.spawnPoints.Clear();
            for (int i = 0; i < SBM.Shared.PlayerSpawnPoint.Count; i++)
            {
                Vector3 byIndex = SBM.Shared.PlayerSpawnPoint.GetByIndex(i);
                __instance.spawnPoints.Add(byIndex);
            }
            var state = UnityEngine.Random.state;
            UnityEngine.Random.InitState(__instance.ResetCount);
            Catobyte.Utilities.ExtensionMethods.Shuffle(__instance.spawnPoints);
            UnityEngine.Random.state = state;
            // end

            Debug.Log("Spawn Count: " + __instance.spawnPoints.Count);

            int playerCount = SBM.Shared.Player.Count;

            for (int j = 0; j < playerCount; j++)
            {
                var player = SBM.Shared.Player.GetByIndex(j);
                if (player == null)
                {
                    continue;
                }

                Vector3 spawnPoint;

                if (j >= __instance.spawnPoints.Count)
                {
                    Vector3 last = __instance.spawnPoints.Last();
                    spawnPoint = new Vector3(last.x + j, last.y, last.z);
                }
                else
                {
                    spawnPoint = __instance.spawnPoints[j];
                }

                player.SpawnPoint = spawnPoint;
                player.Respawn();
            }

            return false;
        }

        // change the SceneState, since CurrentSceneIndex is only set when a new scene is loaded based on that scene's build index.
        // scenes loaded through asset bundles (like the 'base level') are not registered in the build settings, and therefore have a
        // build index of -1, a value which will not be properly sent through the existing SceneData packets.
        [HarmonyPatch(typeof(SBM.Shared.SceneSystem), "GetState")]
        [HarmonyPrefix]
        static bool ModifyCustomSceneState(ref SBM.Shared.SceneState __result)
        {
            if (LevelManager.InLevel)
            {
                __result = new SBM.Shared.SceneState
                {
                    CurrentSceneIndex = 255,
                    TargetSceneIndex = SBM.Shared.SceneSystem.TargetSceneIndex
                };
            }
            else
            {
                __result = new SBM.Shared.SceneState
                {
                    CurrentSceneIndex = SBM.Shared.SceneSystem.CurrentSceneIndex,
                    TargetSceneIndex = SBM.Shared.SceneSystem.TargetSceneIndex
                };
            }

            return false;
        }

        // original method has a check for if playerScene matches CurrentSceneIndex, this will never be true since CurrentSceneIndex is -1 (loaded by assetbundle)
        // and thus is not actually in the scene build index at all.
        [HarmonyPatch(typeof(NetworkSystem), "OnReceivedPlayersData")]
        [HarmonyPrefix]
        static bool OverridePlayerSceneRequirement(NetworkSystem __instance, NetworkUserId senderId, TickNumber tickNumber, NetworkData data)
        {
            if (!LevelManager.InLevel)
            {
                return true;
            }

            NetworkUser userById = __instance.GetUserById(senderId);
            if (userById == null)
            {
                return false;
            }

            var playersData = userById.ReceiveData<SBM.Shared.Networking.Data.PlayersData>(data);

            SBM.Shared.Utilities.CloudDiagnosticsHelper.CloudDiagnostics.ExceptionPinpointer.InspectIfNull(playersData, "pDatas", 820, "Issue #100");

            int localPlayerCount = userById.LocalPlayerCount;
            if (localPlayerCount <= 0)
            {
                return false;
            }

            // determine if custom level, Scene buildIndex of -1 means it was loaded via assetbundle, meaning a custom level.
            // so method should continue as players are (almost certainly) in the same client scenes.

            if ((int)playersData.SceneIndex != SBM.Shared.SceneSystem.CurrentScene.buildIndex)
            {
                if (SBM.Shared.SceneSystem.CurrentScene.buildIndex != -1)
                {
                    return false;
                }
            }

            if (playersData.PhysicsSessionId != Catobyte.Networking.Physics.NetworkPhysics.PhysicsSessionId)
            {
                Debug.Log("[SBM Custom Levels] Physics Session Match: false");
                return false;
            }

            for (int i = 0; i < playersData.Count; i++)
            {
                SBM.Shared.Networking.Data.PlayerData playerData = playersData[i];
                var byNumber = SBM.Shared.Player.GetByNumber((int)playerData.Number);
                if (!(byNumber == null))
                {
                    bool flag = false;
                    for (int j = 0; j < localPlayerCount; j++)
                    {
                        int playerNumber = SBM.Shared.PlayerRoster.GetPlayerNumber(senderId, j);
                        if (playerNumber >= 1 && playerNumber <= 4 && SBM.Shared.PlayerRoster.PlayerIsRegistered(playerNumber))
                        {
                            var byNumber2 = SBM.Shared.Player.GetByNumber(playerNumber);
                            if (byNumber == byNumber2 || byNumber2.Agent.HasAuthorityOfAgent(byNumber.Agent))
                            {
                                flag = true;
                                break;
                            }
                        }
                    }
                    if (flag)
                    {
                        if (byNumber.Alive && byNumber.DeathCount < (int)playerData.DeathCount)
                        {
                            byNumber.KillViaNetwork(playerData.LastDeathType);
                        }
                        if (!byNumber.Alive && playerData.Alive && byNumber.DeathCount == (int)playerData.DeathCount)
                        {
                            byNumber.SpawnPoint = playerData.SpawnPoint;
                            byNumber.Respawn();
                        }
                        if (byNumber.DeathCount == (int)playerData.DeathCount)
                        {
                            if (byNumber.IsNetworkControlled)
                            {
                                byNumber.ApplyPhysicsInput(playerData.LastPhysicsInput);
                            }
                            if (playerData.LegIsBrokenL)
                            {
                                byNumber.Legs.BreakLeftLeg();
                            }
                            if (playerData.LegIsBrokenR)
                            {
                                byNumber.Legs.BreakRightLeg();
                            }
                            byNumber.Wetness = (float)playerData.Wetness / 255f;
                            byNumber.CurrentBurnFactor = (float)playerData.Burntness / 255f;
                        }
                    }
                }
            }

            return false;
        }

        // original method has a check for if playerScene matches CurrentSceneIndex, this will never be true since CurrentSceneIndex is -1 (loaded by assetbundle)
        // and thus is not actually in the scene build index at all.
        [HarmonyPatch(typeof(SBM.Shared.GameManager), "ProcessNetworkGameManagerData")]
        [HarmonyPrefix]
        static bool OverrideGameManagerSceneRequirement(SBM.Shared.GameManager __instance, SBM.Shared.Networking.Data.GameData.GameManagerData data, bool senderIsHost)
        {
            if (!LevelManager.InLevel)
            {
                return true;
            }

            if ((int)data.SceneIndex != SBM.Shared.SceneSystem.CurrentScene.buildIndex)
            {
                if (SBM.Shared.SceneSystem.CurrentScene.buildIndex != -1)
                {
                    return false;
                }
            }

            if (data.ResetCount > __instance.resetCount)
            {
                __instance.resetCount = data.ResetCount;
                __instance.ResetRound(false, 0f);
            }

            if (data.ResetCount == __instance.resetCount && data.RoundState > __instance.roundState)
            {
                SBM.Shared.RoundState roundState = __instance.roundState;
                if (roundState != SBM.Shared.RoundState.Reset)
                {
                    if (roundState == SBM.Shared.RoundState.Started)
                    {
                        __instance.EndRound(0f);
                    }
                }
                else
                {
                    __instance.StartRound(0f);
                }
            }
            if (senderIsHost)
            {
                byte[] playerLives = data.PlayerLives;
                for (int i = 0; i < playerLives.Length; i++)
                {
                    __instance.SetPlayerLives(i + 1, (int)playerLives[i]);
                }
                __instance.SetTeamScore(SBM.Shared.Team.Red, (int)data.ScoreRedTeam);
                __instance.SetTeamScore(SBM.Shared.Team.Blue, (int)data.ScoreBlueTeam);
                SetPropertyValue(__instance, "Winner", SBM.Shared.Player.GetByNumber((int)data.WinningPlayerNumber));
                if (data.RedTeamIsWinner)
                {
                    SetPropertyValue(__instance, "WinningTeam", new SBM.Shared.Team?(SBM.Shared.Team.Red));
                }
                else if (data.BlueTeamIsWinner)
                {
                    SetPropertyValue(__instance, "WinningTeam", new SBM.Shared.Team?(SBM.Shared.Team.Blue));
                }
                else
                {
                    SetPropertyValue(__instance, "WinningTeam", null);
                }
            }
            if (!NetworkSystem.IsHost && senderIsHost)
            {
                __instance.timer.Set(data.RoundTimer);
                __instance.worldTime = data.WorldTime;
            }
            bool flag = false;
            if (data.PauseCount > __instance.pauseCount)
            {
                __instance.pauseCount = data.PauseCount;
                flag = true;
            }
            if (data.ResumeCount > __instance.resumeCount)
            {
                __instance.resumeCount = data.ResumeCount;
                flag = true;
            }
            if (flag)
            {
                if (__instance.pauseCount > __instance.resumeCount)
                {
                    __instance.SetGamePaused(true, false);
                    return false;
                }
                if (__instance.pauseCount == __instance.resumeCount)
                {
                    __instance.SetGamePaused(false, false);
                }
            }

            return false;
        }

        // original method has a check for if playerScene matches CurrentSceneIndex, this will never be true since CurrentSceneIndex is -1 (loaded by assetbundle)
        // and thus is not actually in the scene build index at all.
        [HarmonyPatch(typeof(Catobyte.Networking.Physics.NetworkPhysics), "OnPhysicsDataReceived")]
        [HarmonyPrefix]
        static bool OverridePhysicsSceneRequirement(Catobyte.Networking.Physics.NetworkPhysics __instance, NetworkUserId sender, TickNumber tickNumber, NetworkData networkData)
        {
            if (!LevelManager.InLevel)
            {
                return true;
            }

            var physicsData = (Catobyte.Networking.Physics.Data.PhysicsData)networkData;
            if (!__instance.receivingEnabled)
            {
                return false;
            }

            ((ICopyable<Catobyte.Networking.Physics.Data.PhysicsData>)__instance.lastRxPhysicsData).CopyFrom(physicsData);
            if ((int)physicsData.SceneIndex != __instance.sceneIndex)
            {
                if (SBM.Shared.SceneSystem.CurrentScene.buildIndex != -1)
                {
                    return false;
                }
            }

            if (physicsData.PhysicsSessionId != Catobyte.Networking.Physics.NetworkPhysics.PhysicsSessionId)
            {
                return false;
            }

            var byId = Catobyte.Networking.Physics.Authority.NetworkAgent.GetById(physicsData.AgentId);
            if (byId != null)
            {
                if (byId.Type == Catobyte.Networking.Physics.Authority.AgentType.Local)
                {
                    return false;
                }
                if (physicsData.AuthDecs.Count == 0)
                {
                    byId.ClearAuthorities();
                    return false;
                }

                bool snap = ShouldSnapRemoteAuthDecs(byId, tickNumber);
                byId.ReceiveRemoteAuthDecs(physicsData.AuthDecs, tickNumber, physicsData.AuthChainIndex, physicsData.DeclaredAuthChainIndices, snap);
            }

            return false;
        }

        #endregion
    }
}
