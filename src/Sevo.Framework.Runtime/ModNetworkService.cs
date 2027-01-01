using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Mirror;
using UnityEngine;

namespace Sevo.Framework.Runtime
{
    public static class ModNetworkService
    {
        private struct Packet : NetworkMessage
        {
            public string Channel;
            public byte[] Payload;
        }

        private sealed class Route : IDisposable
        {
            internal string Channel = "";
            internal Action<NetworkConnection, byte[]>? Request;
            internal Action<byte[]>? Update;
            public void Dispose()
            {
                if (routes.TryGetValue(Channel, out var current) && current == this) routes.Remove(Channel);
            }
        }

        private static readonly Dictionary<string, Route> routes = new(StringComparer.Ordinal);
        private static object? serverHandler, clientHandler;
        private static int thread;
        private static bool Active => thread == Environment.CurrentManagedThreadId;
        internal static bool ClientReady => Active && NetworkClient.ready && clientHandler != null;
        public static bool ServerReady => Active && NetworkServer.active && serverHandler != null;
        public const int MaxPayload = 8192;

        public static IDisposable Register(string channel, Action<NetworkConnection, byte[]>? request, Action<byte[]>? update)
        {
            if (!Active || (request == null && update == null)) throw new InvalidOperationException("Network service unavailable or empty route.");
            if (channel == null || channel.Length > 100 || channel.StartsWith("keel:", StringComparison.Ordinal))
                throw new ArgumentException(nameof(channel));
            Sdk.ContentAllocator.ValidateKey(channel);
            return Add(channel, request, update);
        }

        private static Route Add(string channel, Action<NetworkConnection, byte[]>? request, Action<byte[]>? update)
        {
            var route = new Route { Channel = channel, Request = request, Update = update };
            routes.Add(channel, route);
            return route;
        }

        public static bool TryRequest(string channel, byte[] payload)
        {
            if (!Active || clientHandler == null || !NetworkClient.ready || !NetworkClient.isConnected
                || !routes.ContainsKey(channel) || channel.StartsWith("keel:", StringComparison.Ordinal)
                || payload == null || payload.Length > MaxPayload) return false;
            NetworkClient.Send(new Packet { Channel = channel, Payload = payload });
            return true;
        }

        public static bool TryBroadcast(string channel, byte[] payload)
        {
            if (!ServerReady || !routes.ContainsKey(channel) || payload == null || payload.Length > MaxPayload) return false;
            NetworkServer.SendToReady(new Packet { Channel = channel, Payload = payload });
            return true;
        }

        private static void Receive(NetworkConnection? sender, Packet packet)
        {
            if (!Active || packet.Channel == null || packet.Channel.Length > 100 || packet.Payload == null
                || packet.Payload.Length > MaxPayload || !routes.TryGetValue(packet.Channel, out var route)) return;
            try
            {
                if (sender != null) route.Request?.Invoke(sender, packet.Payload);
                else if (!NetworkServer.active) route.Update?.Invoke(packet.Payload);
            }
            catch (Exception error) { Debug.LogException(error); }
        }

        internal static void Enable()
        {
            Writer<Packet>.write = (writer, packet) =>
            {
                writer.WriteString(packet.Channel);
                writer.WriteBytesAndSize(packet.Payload);
            };
            Reader<Packet>.read = reader =>
            {
                var key = reader.ReadString();
                var bytes = reader.ReadBytesAndSizeSegment();
                return new Packet { Channel = key, Payload = bytes.Count <= MaxPayload ? bytes.ToArray() : null! };
            };
            thread = Environment.CurrentManagedThreadId;
            Add("keel:grid", null, GridTelemetryService.Receive);
            Add("keel:recover", null, GridRecoveryService.Receive);
            Tick();
        }

        // Mirror clears its tables on shutdown. Never replace an unrelated handler with the same wire ID.
        private static IDictionary Table(Type type) =>
            (IDictionary)type.GetField("handlers", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!.GetValue(null)!;

        internal static void Tick()
        {
            if (!Active) return;
            try
            {
                var id = MessagePacking.GetId<Packet>();
                if (NetworkServer.active && Table(typeof(NetworkServer))[id] == null)
                {
                    NetworkServer.RegisterHandler<Packet>((connection, packet) => Receive(connection, packet), true);
                    serverHandler = Table(typeof(NetworkServer))[id];
                }
                if (NetworkClient.active && Table(typeof(NetworkClient))[id] == null)
                {
                    NetworkClient.RegisterHandler<Packet>(packet => Receive(null, packet), true);
                    clientHandler = Table(typeof(NetworkClient))[id];
                }
                if (NetworkServer.active && !ReferenceEquals(serverHandler, Table(typeof(NetworkServer))[id])
                    || NetworkClient.active && !ReferenceEquals(clientHandler, Table(typeof(NetworkClient))[id]))
                    throw new InvalidOperationException("Mirror message ID collision.");
            }
            catch (Exception error) { Debug.LogException(error); Stop(); }
        }

        internal static void Stop()
        {
            thread = 0;
            routes.Clear();
            GridTelemetryService.Clear();
            var id = MessagePacking.GetId<Packet>();
            if (serverHandler != null && ReferenceEquals(serverHandler, Table(typeof(NetworkServer))[id]))
                NetworkServer.UnregisterHandler<Packet>();
            if (clientHandler != null && ReferenceEquals(clientHandler, Table(typeof(NetworkClient))[id]))
                NetworkClient.UnregisterHandler<Packet>();
            serverHandler = clientHandler = null;
        }
    }
}
