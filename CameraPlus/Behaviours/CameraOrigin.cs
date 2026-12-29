using UnityEngine;
using CameraPlus.HarmonyPatches;
using CameraPlus.Utilities;
using IPA.Config;
using System;
using UnityEngine.SceneManagement;

namespace CameraPlus.Behaviours
{
    public class CameraOrigin : MonoBehaviour
    {
        internal CameraPlusBehaviour _cameraPlus;
        private Vector3 _position = Vector3.zero;
        private Quaternion _rotation = Quaternion.identity;
        private float _yAngle;
        private Vector3 _multiOffsetPosition;
        private Quaternion _multiOffsetRotation = Quaternion.identity;

        internal void UpdatePose()
        {
            var origin = Plugin.cameraController.origin;
            if (_cameraPlus.Config.cameraExtensions.followNoodlePlayerTrack && origin)
            {
                // Remove the room adjustment before applying camera-local offsets.
                _rotation = origin.rotation * Quaternion.Inverse(RoomAdjustPatch.rotation);
                _position = origin.position - _rotation * RoomAdjustPatch.position;
            }
            else
            {
                _position = Vector3.zero;
                _rotation = Quaternion.identity;
            }

            HandleMultiPlayerLobby();
            HandleMultiPlayerGame();

            transform.SetPositionAndRotation(_position + _multiOffsetPosition, _rotation * _multiOffsetRotation);

            if (_cameraPlus.Config.cameraExtensions.follow360map)
            {
                _yAngle = Mathf.LerpAngle(_yAngle, CameraPlusController.instance._beatLineManagerYAngle, Mathf.Clamp(Time.deltaTime * _cameraPlus.Config.cameraExtensions.rotation360Smooth, 0f, 1f));

                transform.localRotation *= Quaternion.AngleAxis(_yAngle, transform.up);
            }

        }

        internal void GetSpoutPose(Transform camera, out Vector3 position, out Quaternion rotation)
        {
            // Undo only the track motion applied by UpdatePose (Origin * inverse(RoomAdjust)).
            // Multiplayer translation is added in world space, outside that rotation.
            var inverseTrack = Quaternion.Inverse(_rotation);
            position = _multiOffsetPosition + inverseTrack * (camera.position - (_position + _multiOffsetPosition));
            rotation = inverseTrack * camera.rotation;
        }

        internal void GetVmcPose(Transform camera, out Vector3 position, out Quaternion rotation)
        {
            var origin = Plugin.cameraController.origin;
            var extensions = _cameraPlus.Config.cameraExtensions;
            if (origin && extensions.followNoodlePlayerTrack && !extensions.follow360map &&
                _multiOffsetPosition.Equals(Vector3.zero) && _multiOffsetRotation.Equals(Quaternion.identity) &&
                origin.lossyScale == Vector3.one && transform.lossyScale == Vector3.one)
            {
                // UpdatePose sets CameraOrigin = Origin * inverse(RoomAdjust).
                // Cancel Origin before converting the final local TurnToHead pose.
                var inverseRoom = Quaternion.Inverse(RoomAdjustPatch.rotation);
                position = inverseRoom * (camera.localPosition - RoomAdjustPatch.position);
                rotation = inverseRoom * camera.localRotation;
            }
            else if (origin)
            {
                // Preserve additional offsets and cameras that do not follow the player track.
                position = origin.InverseTransformPoint(camera.position);
                rotation = Quaternion.Inverse(origin.rotation) * camera.rotation;
            }
            else
            {
                var inverseRoom = Quaternion.Inverse(RoomAdjustPatch.rotation);
                position = inverseRoom * (camera.position - RoomAdjustPatch.position);
                rotation = inverseRoom * camera.rotation;
            }
        }

        private void HandleMultiPlayerLobby()
        {
            try
            {
                if (!MultiplayerLobbyAvatarPlaceManagerPatch.Instance || !MultiplayerLobbyControllerPatch.Instance.isActiveAndEnabled || _cameraPlus.Config.multiplayer.targetPlayerNumber == 0) return;
                if (MultiplayerSession.LobbyAvatarPlaceList.Count == 0) MultiplayerSession.LoadLobbyAvatarPlace();

                for (int i = 0; i < MultiplayerSession.LobbyAvatarPlaceList.Count; i++)
                {
                    if (i == _cameraPlus.Config.multiplayer.targetPlayerNumber - 1)
                    {
                        _multiOffsetPosition = MultiplayerSession.LobbyAvatarPlaceList[i].position;
                        _multiOffsetRotation = MultiplayerSession.LobbyAvatarPlaceList[i].rotation;
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.Error($"HandleMultiPlayerLobby Error {ex.Message}");
            }
        }
        private void HandleMultiPlayerGame()
        {
            try
            {
                if (SceneManager.GetActiveScene().name == "GameCore" && MultiplayerSession.ConnectedMultiplay)
                {
                    MultiplayerConnectedPlayerFacade player = null;
                    bool TryPlayerFacade;
                    if (MultiplayerPlayersManagerPatch.Instance && _cameraPlus.Config.multiplayer.targetPlayerNumber != 0)
                        foreach (IConnectedPlayer connectedPlayer in MultiplayerSession.ConnectedPlayers)
                            if (_cameraPlus.Config.multiplayer.targetPlayerNumber - 1 == connectedPlayer.sortIndex)
                            {
                                TryPlayerFacade = MultiplayerPlayersManagerPatch.Instance.TryGetConnectedPlayerController(connectedPlayer.userId, out player);
                                if (TryPlayerFacade && player != null)
                                {
                                    _multiOffsetPosition = player.transform.position;
                                    _multiOffsetRotation = player.transform.rotation;
                                }
                                break;
                            }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.Error($"{this.name} HandleMultiPlayerGame Error {ex.Message}");
            }
        }
    }
}
