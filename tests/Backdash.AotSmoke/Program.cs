using System.Numerics;
using Backdash;
using Backdash.AotSmoke;
using Backdash.Serialization;

// Runs a sync test session (save, load, rollback and checksum on every frame) with a generated state
// serializer. Any desync throws, so a successful run means the native build behaves like the managed one.
const int targetFrame = 300;

SmokeGame game = new();
using var session = RollbackNetcode
    .WithInputType<Buttons>()
    .WithPlayers(NetcodePlayer.CreateLocal(), NetcodePlayer.CreateLocal())
    .WithHandler(game)
    .WithLogLevel(LogLevel.Warning)
    .ForSyncTest(o => o.CheckDistanceFrames = 4)
    .Build();

game.Session = session;
session.Start();

while (session.CurrentFrame.Number < targetFrame)
    game.Update();

Console.WriteLine($"AOT smoke test passed: {targetFrame} frames, {game.Describe()}");
return 0;

namespace Backdash.AotSmoke
{
    [Flags]
    public enum Buttons : byte
    {
        None = 0,
        Left = 1 << 0,
        Right = 1 << 1,
        Jump = 1 << 2,
    }

    public sealed class PlayerState
    {
        public Vector2 Position;
        public Buttons LastInput;
        public int Score { get; set; }
    }

    public sealed class GameState
    {
        public int Frame;
        public PlayerState[] Players = [new(), new()];
        public Frame[] History = new Frame[4];
    }

    [BinarySerializer<PlayerState>]
    public partial class PlayerStateSerializer;

    [BinarySerializer<GameState>]
    public partial class GameStateSerializer;

    public sealed class SmokeGame : INetcodeSessionHandler
    {
        GameState state = new();

        public INetcodeSession<Buttons> Session { get; set; } = null!;

        public string Describe() =>
            string.Join(", ", state.Players.Select(p => $"(x: {p.Position.X}, score: {p.Score})"));

        public void Update()
        {
            Session.BeginFrame();
            var frame = Session.CurrentFrame.Number;
            foreach (var player in Session.GetPlayers())
                Session.AddLocalInput(player, (Buttons)((frame / (player.Index + 2)) % 8));

            if (Session.SynchronizeInputs() is not ResultCode.Ok)
                return;

            Simulate();
            Session.AdvanceFrame();
        }

        void Simulate()
        {
            var inputs = Session.CurrentInputs;
            for (var i = 0; i < Session.NumberOfPlayers; i++)
            {
                var player = state.Players[i];
                var input = inputs[i];
                if (input.HasFlag(Buttons.Left)) player.Position.X -= 1.5f;
                if (input.HasFlag(Buttons.Right)) player.Position.X += 2;
                if (input.HasFlag(Buttons.Jump)) player.Score += (int)(Session.Random.Next() % 5);
                player.LastInput = input;
            }

            state.History[state.Frame % state.History.Length] = Session.CurrentFrame;
            state.Frame++;
        }

        public void SaveState(Frame frame, ref readonly BinaryBufferWriter writer) =>
            GameStateSerializer.Shared.Serialize(in writer, in state);

        public void LoadState(Frame frame, ref readonly BinaryBufferReader reader) =>
            GameStateSerializer.Shared.Deserialize(in reader, ref state);

        public void AdvanceFrame()
        {
            Session.SynchronizeInputs();
            Simulate();
            Session.AdvanceFrame();
        }

        public void OnSessionStart() { }
        public void OnSessionClose() { }
        public void TimeSync(FrameSpan framesAhead) { }
        public void OnPeerEvent(NetcodePlayer player, in PeerEventInfo evt) { }
    }
}
