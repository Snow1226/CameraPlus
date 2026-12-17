using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using CameraPlus.Behaviours;

namespace CameraPlus.VMCProtocol
{
    public class ExternalSender : MonoBehaviour
    {
        internal List<SendTask> sendTasks = new List<SendTask>();

        internal class SendTask
        {
            internal CameraPlusBehaviour parentBehaviour = null;
            internal OscClient client = null;
            private readonly float[] _pose = new float[8];
            private Task _pending;
            private Quaternion _previous = Quaternion.identity;

            internal void Submit(Vector3 position, Quaternion rotation, float fov)
            {
                // Only the OSC worker reads this buffer until the send completes.
                if (_pending != null)
                {
                    if (!_pending.IsCompleted) return;
                    if (_pending.IsFaulted) Plugin.Log.Error($"VMC send failed: {_pending.Exception}");
                }

                // Equivalent quaternion signs should not cause jumps in interpolating receivers.
                if (Quaternion.Dot(_previous, rotation) < 0f)
                    rotation = new Quaternion(-rotation.x, -rotation.y, -rotation.z, -rotation.w);
                _previous = rotation;
                _pose[0] = position.x;
                _pose[1] = position.y;
                _pose[2] = position.z;
                _pose[3] = rotation.x;
                _pose[4] = rotation.y;
                _pose[5] = rotation.z;
                _pose[6] = rotation.w;
                _pose[7] = fov;
                _pending = Task.Run(() => client.Send("/VMC/Ext/Cam", "Camera", _pose));
            }
        }

        internal void AddSendTask(CameraPlusBehaviour camplus,string address = "127.0.0.1", int port = 39540)
        {
            if (sendTasks.Find(x => x.parentBehaviour == camplus) != null)
            {
                Plugin.Log.Error($"Instance of OscClient for {camplus.name} Already Exists.");
                return;
            }
            SendTask sendTask = new SendTask();
            sendTask.parentBehaviour = camplus;
            sendTask.client = new OscClient(address, port);
            if (sendTask.client != null)
            {
                Plugin.Log.Notice($"Instance of OscClient {camplus.name} : {address}:{port} Starting.");
                sendTasks.Add(sendTask);
            }
            else
                Plugin.Log.Error($"Instance of OscClient Not Starting.");
        }

        internal void RemoveTask(CameraPlusBehaviour camplus)
        {
            foreach(SendTask sendTask in sendTasks)
            {
                if (sendTask.parentBehaviour == camplus)
                {
#if DEBUG
                    Plugin.Log.Notice($"Instance of OscClient {sendTask.parentBehaviour.name} Stopping.");
#endif
                    sendTasks.Remove(sendTask);
                    break;
                }
            }
        }

        internal void SendCameraPose(CameraPlusBehaviour camera, Vector3 position, Quaternion rotation)
        {
            foreach (var task in sendTasks)
            {
                if (task.parentBehaviour != camera) continue;
                task.Submit(position, rotation, camera.FOV);
                return;
            }
        }
    }
}
