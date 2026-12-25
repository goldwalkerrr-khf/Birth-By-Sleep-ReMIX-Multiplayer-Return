using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using MirageNet.Core;
using MirageNet.Net;

namespace MirageNet.Game
{
    /// <summary>
    /// The effects of finishers, D-Links and Shotlocks for everyone (docs/RE-NOTES.md §23).
    ///
    /// The other players' games replay a move from its motion and from the projectiles it makes (sub_14026DF60,
    /// sub_140217AA0). Effects that belong to neither exist only in the game of whoever does the move, on the PSP as well:
    /// the discs on the floor of the Rhythm Mixer finisher, the glow of a Shotlock, most of what a D-Link finisher shows.
    /// The player who fades out for such a move also stayed in full view for the others (2026-12-25, tenth test).
    ///
    /// The two functions that make these effects are hooked for exactly the calls that only a player's own moves reach.
    /// What they made is told every frame (<see cref="EffectWire"/>) for as long as it exists, with where it is, its size
    /// and its colour, and the others' games make, move and end the same effects with the same functions.
    /// </summary>
    public static unsafe class EffectSync
    {
        /// <summary>[Arena] ShowMoveEffects: show the others' effects. (This player's are told either way.)</summary>
        public static bool ShowOthers = true;

        public static bool Installed { get; private set; }

        private const long RvaMakeFree = 0x131DC0;      // sub_140131DC0(file, number, kind, position, rotation, start, layer) -> handle
        private const long RvaMakeAttached = 0x12FEE0;  // sub_14012FEE0(file, number, kind, node, offset, rotation, start, layer) -> handle
        private const string MakerStart = "48 8B C4 48 89 58 08"; // of both: mov rax, rsp | mov [rax+8], rbx

        /// <summary>
        /// The calls (RVA) of the two functions that the local player's update (sub_140220550) reaches and a remote
        /// player's (sub_1402710F0) does not. Three more are left out on purpose: a prize that appears (0x1EA43B), the
        /// after-images, which a remote player's update makes itself (0x220A39), and leaving the lobby (0x34FA80).
        /// </summary>
        public static readonly int[] FreeCalls =
        {
            0x2887AB, 0x288ADB, 0x288FD5,             // Rhythm Mixer: discs, ring, last disc (p_st_20_rmr 7, 0x10, 8)
            0x287BF2, 0x287F9E,                       // command 0x1C (p_st_13_gsd)
            0x2463A5, 0x2470A3, 0x24767B,             // D-Link finishers: p_dl_do0, do1; p_dl_go0; p_dl_go1
            0x245983, 0x245BEA,                       // p_dl_cd0, cd1
            0x24930C, 0x24939B,                       // p_dl_ma1
            0x24B198, 0x24B55B,                       // p_dl_pt1
            0x254ED1,                                 // p_dl_te1, up to 16 of them
            0x24ED32, 0x24F125,                       // b11ex00
            0x27E78B, 0x2822F6, 0x282738,             // Shotlocks: the start (p_sl_com 0), the release (each its own)
            0x224DCF, 0x229DE9, 0x2842FA,             // single commands: p_ju_car, p_cl_mgb, p_cl_bsl
            0x23E9C0, 0x273AC5, 0x2750B8, 0x2750DE,   // hits and group commands of particular bosses: e_ex210, B20cd00, n04yt_000
        };

        public static readonly int[] AttachedCalls =
        {
            0x245C38, 0x245E40,                       // p_dl_cd1
            0x248617, 0x2493E2,                       // p_dl_ma0 (on a projectile), p_dl_ma1
            0x24A03E, 0x24A618,                       // p_dl_pe0, pe1
            0x24DD44,                                 // p_dl_st1
            0x24F215, 0x280424, 0x280792,             // b11ex00, the last two its Shotlock
            0x282059, 0x2824C0,                       // Shotlocks: charging (each its own)
            0x22997C,                                 // p_cl_mgb
        };

        // ---- the player (docs/RE-NOTES.md §10)
        private const int Skeleton = 0x68;       // +0x10 -> pointer to the nodes, +0x18 u16 their number; also an effect's scene
        private const int NodesAt = 0x10, NodeCount = 0x18, NodeBytes = 0x100;
        private const int OwnerIndex = 0x746;    // the player's own mark for effects (sub_1401322E0)
        private const int ActionState = 0x304, Flags = 0x318, Flags3 = 0x320, BodyFlags = 0x194;
        private const int BodyModel = 0x70, ModelAlpha = 0x8C, BodyScale = 0x110;
        private const int WeaponShown = 0x24C;   // of the weapon: bit 0 it is out

        // ---- a node: its place relative to its parent (row vectors, position in the fourth row), and in the world
        private const int NodeLocal = 0x00, NodeWorld = 0xC0, NodeFlags = 0x44; // bit 0: the place changed

        // ---- an effect (CEffect, 0x90 bytes)
        private const int FxScale = 0x10, FxColour = 0x20, FxScene = 0x40, FxFlags = 0x50, FxKind = 0x54;
        private const int FxStrength = 0x58, FxStrengthStep = 0x5C;
        private const uint FxAttached = 0x10, FxFading = 0x10000, FxRunningOut = 0x1000000;

        /// <summary>An effect that is gone is still told while it is younger than this: the packet that made it may be lost.</summary>
        public const int YoungFrames = 12;
        /// <summary>The empty picture goes out this often after the last effect; then nothing does.</summary>
        public const int LastWords = 30;
        /// <summary>An effect whose end nobody announced (cancelled, or its sender is gone) fades within so many frames.</summary>
        public const int CutFade = 8;
        /// <summary>Frames to try to make an effect whose file may still be loading.</summary>
        public const int MostTries = 60;
        /// <summary>How long an effect may play that was over in its sender's game before it was made here.</summary>
        public const int LateFrames = 120;

        /// <summary>What this needs of the game; the tests have their own.</summary>
        internal interface IGame
        {
            IntPtr Find(int handle);                                                     // the effect, or null once it is gone
            int Make(string file, int number, int kind, IntPtr node, byte owner);        // on a node, or free at the origin (null)
            void Placed(IntPtr node);                                                    // the place in the node changed
            void Detach(IntPtr effect);
            void RunOut(IntPtr effect);                                                  // makes no more particles; those there finish
            void FadeOut(IntPtr effect, int frames);
        }

        internal static IGame Game;

        // ================================================================ this player's effects

        private sealed class Mine
        {
            public int Handle, Age;
            public bool Seen;                  // Last is filled in
            public bool Attached;              // to a node of the player
            public EffectWire.Effect Last;
        }

        private static readonly List<Mine> Made = new List<Mine>();
        private static byte _nextId;
        private static ushort _sequence;
        private static int _silent = LastWords;  // frames without anything to tell
        private static bool _vanishing;          // the body is on its way out or back in
        private static byte* _player;            // the local player while others are to see it, else null
        private static int _told, _shown;
        private static readonly HashSet<string> Unknown = new HashSet<string>();

        /// <summary>
        /// The game just made an effect at one of the calls above: <paramref name="handle"/> (0: it could not),
        /// <paramref name="node"/> what it is attached to, or null.
        /// </summary>
        internal static void OnMade(int handle, string file, int number, int kind, IntPtr node)
        {
            if (_player == null || handle == 0 || Made.Count >= EffectWire.MaxEffects) return;
            int index = EffectWire.FileIndex(file);
            if (index < 0 || number < 0 || number > 255)
            {
                if (Unknown.Add(file)) Log.Info("EffectSync: the others won't see effect " + number + " of " + file + " (not a known one)");
                return;
            }
            var m = new Mine { Handle = handle, Last = EffectWire.Effect.Plain() };
            m.Last.Id = FreeId();
            m.Last.File = (byte)index;
            m.Last.Number = (byte)number;
            m.Last.Kind = (byte)kind;
            int at = node == IntPtr.Zero ? -1 : NodeIndex(_player, (byte*)node);
            if (at >= 0 && at <= 255) { m.Attached = true; m.Last.Node = (byte)at; }
            Made.Add(m);
            _told++;
        }

        private static byte FreeId()
        {
            for (int i = 0; i < 256; i++)
            {
                byte id = _nextId++;
                bool used = false;
                foreach (Mine m in Made) used |= m.Last.Id == id;
                if (!used) return id;
            }
            return _nextId; // never: at most 32 are in use
        }

        /// <summary>The node's place in the player's skeleton, or -1 for a node of something else (a projectile).</summary>
        private static int NodeIndex(byte* player, byte* node)
        {
            int count;
            byte* first = Nodes(player, out count);
            if (first == null || node < first || node >= first + (long)count * NodeBytes) return -1;
            return (int)((node - first) / NodeBytes);
        }

        private static byte* Nodes(byte* owner, out int count)
        {
            count = 0;
            byte* skeleton = *(byte**)(owner + Skeleton);
            return SceneNodes(skeleton, out count);
        }

        private static byte* SceneNodes(byte* scene, out int count)
        {
            count = 0;
            if (scene == null) return null;
            byte** list = *(byte***)(scene + NodesAt);
            if (list == null) return null;
            count = *(ushort*)(scene + NodeCount);
            return *list;
        }

        private static byte* RootNode(byte* effect)
        {
            int count;
            return SceneNodes(*(byte**)(effect + FxScene), out count);
        }

        /// <summary>
        /// Every match frame before the game's update: what the others should see of the local player
        /// <paramref name="player"/> besides what the game itself sends, or null if there is nothing (more) to say. From
        /// here on until the next call the game's new effects count as this player's.
        /// </summary>
        public static EffectWire.Message Tell(IntPtr player)
        {
            _player = (byte*)player;
            if (_player == null || Game == null) { Made.Clear(); return null; }
            var m = new EffectWire.Message();
            for (int i = 0; i < Made.Count; i++)
            {
                Mine x = Made[i];
                if (x.Age < 255) x.Age++;
                byte* e = (byte*)Game.Find(x.Handle);
                bool there = e != null && Read(e, x);
                if (!there && (!x.Seen || x.Age > YoungFrames)) { Made.RemoveAt(i--); continue; }
                x.Last.IsGone = !there;
                x.Last.Age = (byte)x.Age;
                m.Effects.Add(x.Last);
            }
            Body(_player, m);
            if (m.Effects.Count > 0 || m.Opacity != 255 || m.Size != 100) _silent = 0;
            else if (_silent >= LastWords) return null;
            else _silent++;
            m.Sequence = ++_sequence;
            return m;
        }

        /// <summary>Takes an effect's place and looks from the game; false if it has no scene (any more).</summary>
        private static bool Read(byte* e, Mine x)
        {
            byte* node = RootNode(e);
            if (node == null) return false;
            uint flags = *(uint*)(e + FxFlags);
            if ((flags & FxAttached) == 0) x.Attached = false; // let go: from now on it stays where it is
            x.Last.IsAttached = x.Attached;
            float* m = (float*)(node + (x.Attached ? NodeLocal : NodeWorld));
            x.Last.X = m[12]; x.Last.Y = m[13]; x.Last.Z = m[14];
            Turns.FromRows(m, ref x.Last);
            float* scale = (float*)(e + FxScale), colour = (float*)(e + FxColour);
            x.Last.ScaleX = scale[0]; x.Last.ScaleY = scale[1]; x.Last.ScaleZ = scale[2];
            x.Last.Red = colour[0]; x.Last.Green = colour[1]; x.Last.Blue = colour[2]; x.Last.Alpha = colour[3];
            x.Last.Kind = (byte)*(int*)(e + FxKind);
            bool fading = (flags & FxFading) != 0;
            x.Last.IsEnding = fading || (flags & FxRunningOut) != 0;
            x.Last.Fade = 0;
            if (fading)
            {
                float left = *(float*)(e + FxStrength) / -*(float*)(e + FxStrengthStep);
                x.Last.Fade = left >= 1f && left < 255f ? (byte)left : (byte)1;
            }
            x.Seen = true;
            return true;
        }

        /// <summary>
        /// How much of the body its own game shows. The game also hides a player whose camera is right behind them, every
        /// frame that none of the marks below is set (end of sub_140220550): that is nobody else's business.
        /// </summary>
        private static void Body(byte* player, EffectWire.Message m)
        {
            byte* model = *(byte**)(player + BodyModel);
            if (model == null) return;
            float alpha = *(float*)(model + ModelAlpha);
            bool onPurpose = (*(uint*)(player + Flags) & 0x2002010u) != 0 || (*(uint*)(player + Flags3) & 0x104000u) != 0 ||
                             *(int*)(player + ActionState) == PlayerSync.FallenState;
            if (!(alpha < 0.996f)) _vanishing = false;          // (no number: as usual)
            else if (onPurpose) _vanishing = true;              // and on until it is back, when the marks are gone again
            if (_vanishing) m.Opacity = (byte)(Math.Max(0f, alpha) * 255f);
            if (!_vanishing && !onPurpose) return;
            float size = *(float*)(player + BodyScale) * 100f;
            if (size >= 0f && size <= 255f) m.Size = (byte)(size + 0.5f);
        }

        // ================================================================ the others' effects here

        private sealed class Copy
        {
            public byte Id;
            public int Handle, Tries, Late;
            public bool Attached, Ended, Listed;
            public EffectWire.Effect Last;
        }

        private sealed class Other
        {
            public readonly List<Copy> Copies = new List<Copy>();
            public readonly List<Copy> Late = new List<Copy>(); // over for their sender, playing to their own end here
            public byte Opacity = 255, Size = 100;
        }

        private static readonly Other[] Others = NewOthers();
        private static readonly HashSet<int> Missing = new HashSet<int>();

        private static Other[] NewOthers()
        {
            var all = new Other[NetLib.MaxSlots];
            for (int i = 0; i < all.Length; i++) all[i] = new Other();
            return all;
        }

        /// <summary>How visible (0..1) the body of the player in net slot <paramref name="net"/> is in their own game.</summary>
        public static float BodyOpacity(int net) { return Others[net].Opacity / 255f; }

        /// <summary>And its size, 1 as usual.</summary>
        public static float BodySize(int net) { return Others[net].Size / 100f; }

        /// <summary>
        /// Every match frame before the game's update: the effects of the remote player <paramref name="player"/> in net
        /// slot <paramref name="net"/> as their game told them last, null for nothing (or nothing lately).
        /// </summary>
        public static void Show(IntPtr player, int net, EffectWire.Message m)
        {
            Other o = Others[net];
            o.Opacity = m == null ? (byte)255 : m.Opacity;
            o.Size = m == null ? (byte)100 : m.Size;
            if (Game == null) return;
            foreach (Copy c in o.Copies) c.Listed = false;
            if (m != null && ShowOthers)
                for (int i = 0; i < m.Effects.Count; i++) ShowOne((byte*)player, net, o, m.Effects[i]);
            for (int i = 0; i < o.Copies.Count; i++)
            {
                Copy c = o.Copies[i];
                if (c.Listed) continue;
                Cut(c);
                o.Copies.RemoveAt(i--);
            }
            for (int i = 0; i < o.Late.Count; i++)
            {
                Copy c = o.Late[i];
                if (--c.Late > 0) continue;
                Cut(c); // one that goes on until it is told to end
                o.Late.RemoveAt(i--);
            }
        }

        private static void ShowOne(byte* player, int net, Other o, EffectWire.Effect e)
        {
            Copy c = null;
            foreach (Copy x in o.Copies) if (x.Id == e.Id) { c = x; break; }
            bool news = c == null;
            if (news)
            {
                c = new Copy { Id = e.Id };
                o.Copies.Add(c);
                if (e.IsEnding) c.Ended = true; // seen for the first time on its way out: not worth it
            }
            c.Listed = true;
            if (c.Handle == 0 && !c.Ended && c.Tries < MostTries)
            {
                c.Tries++;
                Create(player, net, c, e);
                if (c.Handle == 0 && c.Tries == MostTries && Missing.Add(e.File << 8 | e.Number))
                    Log.Info("EffectSync: effect " + e.Number + " of " + EffectWire.Files[e.File] + " can't be shown for net slot " + net + " (its file is not loaded here)");
            }
            if (e.IsGone)
            {
                // Its sender's is over. One that was only made now has just begun: it plays to its own end.
                if (!news) Cut(c);
                else if (c.Handle != 0) o.Late.Add(new Copy { Handle = c.Handle, Late = LateFrames });
                c.Ended = true;
                return;
            }
            if (c.Handle == 0 || c.Ended) return;
            byte* fx = (byte*)Game.Find(c.Handle);
            if (fx == null) return; // over by itself
            if (c.Attached && !e.IsAttached) { Game.Detach((IntPtr)fx); c.Attached = false; }
            if (!news && !e.LooksLike(c.Last)) Dress(fx, e);
            c.Last = e;
            if (!e.IsEnding) return;
            if (e.Fade == 0) Game.RunOut((IntPtr)fx); else Game.FadeOut((IntPtr)fx, e.Fade);
            c.Ended = true;
        }

        private static void Create(byte* player, int net, Copy c, EffectWire.Effect e)
        {
            byte* node = null;
            if (e.IsAttached)
            {
                int count;
                node = Nodes(player, out count);
                if (node == null) return;
                if (e.Node < count) node += e.Node * NodeBytes;
            }
            c.Handle = Game.Make(EffectWire.Files[e.File], e.Number, e.Kind, (IntPtr)node, player[OwnerIndex]);
            if (c.Handle == 0) return;
            c.Attached = e.IsAttached;
            c.Last = e;
            byte* fx = (byte*)Game.Find(c.Handle);
            if (fx != null) Dress(fx, e);
            if (_shown++ < 60) Log.Info("EffectSync: net slot " + net + " shows effect " + e.Number + " of " + EffectWire.Files[e.File]);
        }

        /// <summary>Puts an effect where its sender has it, in that size and colour.</summary>
        private static void Dress(byte* fx, EffectWire.Effect e)
        {
            float* scale = (float*)(fx + FxScale), colour = (float*)(fx + FxColour);
            scale[0] = e.ScaleX; scale[1] = e.ScaleY; scale[2] = e.ScaleZ;
            colour[0] = e.Red; colour[1] = e.Green; colour[2] = e.Blue; colour[3] = e.Alpha;
            byte* node = RootNode(fx);
            if (node == null) return;
            float* m = (float*)(node + NodeLocal);
            Turns.ToRows(e, m);
            m[12] = e.X; m[13] = e.Y; m[14] = e.Z; m[15] = 1f;
            *(uint*)(node + NodeFlags) |= 1;
            Game.Placed((IntPtr)node);
            *(uint*)(node + NodeFlags) |= 1; // as the game does after making one (sub_14012F640): placed again in its update
        }

        /// <summary>Ends an effect nobody announced the end of.</summary>
        private static void Cut(Copy c)
        {
            if (c.Handle == 0 || c.Ended) return;
            c.Ended = true;
            IntPtr fx = Game.Find(c.Handle);
            if (fx != IntPtr.Zero) Game.FadeOut(fx, CutFade);
        }

        /// <summary>The player in net slot <paramref name="net"/> has no character here (any more).</summary>
        public static void Forget(int net)
        {
            Other o = Others[net];
            o.Opacity = 255;
            o.Size = 100;
            if (Game != null)
            {
                foreach (Copy c in o.Copies) Cut(c);
                foreach (Copy c in o.Late) Cut(c);
            }
            o.Copies.Clear();
            o.Late.Clear();
            Dimmed[net] = Resized[net] = false; // their next character comes as usual
        }

        /// <summary>No match (any more). The game ends the effects of the room it leaves by itself.</summary>
        public static void Reset()
        {
            if (_told + _shown > 0) Log.Info("EffectSync: this match had " + _told + " effects of this player's moves for the others and " + _shown + " of theirs here");
            _player = null;
            Made.Clear();
            _silent = LastWords;
            _vanishing = false;
            _told = _shown = 0;
            foreach (Other o in Others) { o.Copies.Clear(); o.Late.Clear(); o.Opacity = 255; o.Size = 100; }
            for (int i = 0; i < Dimmed.Length; i++) Dimmed[i] = Resized[i] = false;
            Missing.Clear();
        }

        // ================================================================ the body of a remote player

        private static readonly bool[] Dimmed = new bool[NetLib.MaxSlots], Resized = new bool[NetLib.MaxSlots];

        /// <summary>
        /// Shows as much of the remote player <paramref name="pl"/> as their own game does, keyblade included. True while that
        /// is not all of them, and in the frame in which it is again; else nothing was done.
        /// </summary>
        internal static bool FadeBody(byte* pl, int net)
        {
            float opacity = BodyOpacity(net), size = BodySize(net);
            byte* weapon = *(byte**)(pl + PlayerSync.Weapon);
            if (size != 1f || Resized[net])
            {
                Resized[net] = size != 1f;
                SetSize(pl, size);
                if (weapon != null) SetSize(weapon, size);
            }
            if (opacity >= 1f && !Dimmed[net]) return false;
            Dimmed[net] = opacity < 1f;
            SetOpacity(pl, opacity);
            // a keyblade that is put away has an opacity of its own, 0
            if (weapon != null && (*(uint*)(weapon + WeaponShown) & 1) != 0) SetOpacity(weapon, opacity);
            return true;
        }

        private static void SetSize(byte* body, float size)
        {
            float* s = (float*)(body + BodyScale);
            s[0] = s[1] = s[2] = size;
        }

        private static void SetOpacity(byte* body, float opacity)
        {
            byte* model = *(byte**)(body + BodyModel);
            if (model == null) return;
            *(float*)(model + ModelAlpha) = opacity;
            *(uint*)(body + BodyFlags) &= ~2u; // no fade of the game's own on top
        }

        // ================================================================ the game's functions

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int MakeFreeFn(IntPtr file, int number, int kind, IntPtr position, IntPtr rotation, int start, int layer);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int MakeAttachedFn(IntPtr file, int number, int kind, IntPtr node, IntPtr offset, IntPtr rotation, int start, int layer);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr FindFn(int handle);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void EndFn(IntPtr effect, float a, float b);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void PartFn(IntPtr effect, int part);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void OwnerFn(byte owner);

        // kept for the life of the process: the game holds pointers to them
        private static readonly MakeFreeFn OnFree = MadeFree;
        private static readonly MakeAttachedFn OnAttached = MadeAttached;
        private static MakeFreeFn _makeFree;
        private static MakeAttachedFn _makeAttached;

        private sealed class RealGame : IGame
        {
            private readonly FindFn _find = Native.Bind<FindFn>(0x130C00, "40 53 48 83 EC 20 8B D1 33 DB 48 8B 0D");
            private readonly EndFn _runOut = Native.Bind<EndFn>(0x12B8A0, "48 89 5C 24 10 57 48 83 EC 40 48 8B 79 48");
            private readonly EndFn _fade = Native.Bind<EndFn>(0x12B4A0, "48 89 5C 24 08 57 48 83 EC 40 8B 41 50 33 FF 0F");
            private readonly PartFn _detach = Native.Bind<PartFn>(0x12B300, "40 57 41 54 48 83 EC 38 4C 8B 41 40 48 8B F9 4C");
            private readonly PartFn _placed = Native.Bind<PartFn>(0x0F2F50, "48 89 6C 24 10 48 89 74 24 18 57 48 83 EC 20 48");
            private readonly OwnerFn _owner = Native.Bind<OwnerFn>(0x1322E0, "88 0D 42 47 E5 08 C3");
            private readonly Dictionary<string, IntPtr> _names = new Dictionary<string, IntPtr>();

            public IntPtr Find(int handle) { return _find(handle); }

            public int Make(string file, int number, int kind, IntPtr node, byte owner)
            {
                IntPtr name;
                if (!_names.TryGetValue(file, out name)) _names[file] = name = Marshal.StringToHGlobalAnsi(file); // the game may keep it
                _owner(owner);
                return node == IntPtr.Zero ? _makeFree(name, number, kind, IntPtr.Zero, IntPtr.Zero, 0, 0)
                                           : _makeAttached(name, number, kind, node, IntPtr.Zero, IntPtr.Zero, 0, 0);
            }

            public void Placed(IntPtr node) { _placed(node, 0); }
            public void Detach(IntPtr effect) { _detach(effect, -1); }
            public void RunOut(IntPtr effect) { _runOut(effect, 0f, 0f); }
            public void FadeOut(IntPtr effect, int frames) { _fade(effect, frames, frames); }
        }

        public static void Install()
        {
            // Everything is checked before anything is patched.
            Verify(0x131DC0, "48 8B C4 48 89 58 08 48 89 68 10 48 89 70 18 48"); // RvaMakeFree
            Verify(0x12FEE0, "48 8B C4 48 89 58 08 48 89 68 10 48 89 70 18 48"); // RvaMakeAttached
            VerifyCalls(FreeCalls, RvaMakeFree);
            VerifyCalls(AttachedCalls, RvaMakeAttached);
            var game = new RealGame();
            _makeFree = Hook<MakeFreeFn>("effects of a player's own moves (1 of 2)", RvaMakeFree, FreeCalls, Marshal.GetFunctionPointerForDelegate(OnFree));
            _makeAttached = Hook<MakeAttachedFn>("effects of a player's own moves (2 of 2)", RvaMakeAttached, AttachedCalls, Marshal.GetFunctionPointerForDelegate(OnAttached));
            Game = game;
            Installed = true;
        }

        private static void Verify(long rva, string expected)
        {
            byte[] want = Hex(expected);
            byte* p = (byte*)Native.Rva(rva);
            for (int i = 0; i < want.Length; i++)
                if (p[i] != want[i]) throw new InvalidOperationException("code at RVA 0x" + rva.ToString("X") + " does not match");
        }

        // (tools/re/check-game.py --deep finds the lists and their targets through the two calls above)
        private static void VerifyCalls(int[] calls, long target)
        {
            foreach (int rva in calls)
            {
                byte* p = (byte*)Native.Rva(rva);
                if (p[0] != 0xE8 || rva + 5 + *(int*)(p + 1) != target)
                    throw new InvalidOperationException("code at RVA 0x" + rva.ToString("X") + " does not call 0x" + target.ToString("X"));
            }
        }

        /// <summary>Sends the calls in <paramref name="calls"/> to <paramref name="managed"/>; returns the function without that.</summary>
        private static T Hook<T>(string name, long rva, int[] calls, IntPtr managed) where T : class
        {
            var table = new List<byte>();
            foreach (int call in calls) table.AddRange(BitConverter.GetBytes(Native.Rva(call + 5).ToInt64()));
            table.AddRange(new byte[8]);
            long at = CodePatch.AllocateCode(table.ToArray());
            long plain = 0;
            CodePatch.Install(name, rva, MakerStart, cave =>
            {
                int skip;
                byte[] code = FilterCode(at, managed.ToInt64(), Hex(MakerStart), out skip);
                plain = cave + skip;
                return code;
            });
            return (T)(object)Marshal.GetDelegateForFunctionPointer(new IntPtr(plain), typeof(T));
        }

        /// <summary>
        /// The new start of a function: a call that returns to one of the addresses in <paramref name="table"/> (0 ends it)
        /// goes to <paramref name="target"/> instead, with everything as it was passed; any other goes on into the function.
        /// <paramref name="plain"/> is where the function starts without this test. Uses rax, r10 and r11, which are free there.
        /// </summary>
        public static byte[] FilterCode(long table, long target, byte[] replaced, out int plain)
        {
            var b = new List<byte>();
            b.AddRange(new byte[] { 0x48, 0x8B, 0x04, 0x24 });                              // mov rax, [rsp]   ; where the call returns to
            b.AddRange(new byte[] { 0x49, 0xBA }); b.AddRange(BitConverter.GetBytes(table)); // mov r10, table
            int next = b.Count;
            b.AddRange(new byte[] { 0x4D, 0x8B, 0x1A });                                    // next: mov r11, [r10]
            b.AddRange(new byte[] { 0x4D, 0x85, 0xDB });                                    // test r11, r11
            b.AddRange(new byte[] { 0x74, 0 });                                             // jz plain
            int toPlain = b.Count;
            b.AddRange(new byte[] { 0x49, 0x83, 0xC2, 0x08 });                              // add r10, 8
            b.AddRange(new byte[] { 0x4C, 0x39, 0xD8 });                                    // cmp rax, r11
            b.AddRange(new byte[] { 0x75, 0 });                                             // jne next
            b[b.Count - 1] = (byte)(next - b.Count);
            b.AddRange(new byte[] { 0x48, 0xB8 }); b.AddRange(BitConverter.GetBytes(target)); // mov rax, target
            b.AddRange(new byte[] { 0xFF, 0xE0 });                                          // jmp rax
            plain = b.Count;
            b[toPlain - 1] = (byte)(plain - toPlain);
            b.AddRange(replaced);                                                           // plain: the replaced instructions
            return b.ToArray();
        }

        private static byte[] Hex(string s) { return Array.ConvertAll(s.Split(' '), x => Convert.ToByte(x, 16)); }

        private static int MadeFree(IntPtr file, int number, int kind, IntPtr position, IntPtr rotation, int start, int layer)
        {
            int handle = _makeFree(file, number, kind, position, rotation, start, layer);
            Note(handle, file, number, kind, IntPtr.Zero);
            return handle;
        }

        private static int MadeAttached(IntPtr file, int number, int kind, IntPtr node, IntPtr offset, IntPtr rotation, int start, int layer)
        {
            int handle = _makeAttached(file, number, kind, node, offset, rotation, start, layer);
            Note(handle, file, number, kind, node);
            return handle;
        }

        private static bool _failed;

        private static void Note(int handle, IntPtr file, int number, int kind, IntPtr node)
        {
            try
            {
                if (_player != null && file != IntPtr.Zero) OnMade(handle, Marshal.PtrToStringAnsi(file), number, kind, node);
            }
            catch (Exception ex)
            {
                if (_failed) return;
                _failed = true;
                Log.Error("EffectSync: an effect could not be noted", ex); // the game's own effect is there all the same
            }
        }
    }

    /// <summary>Turns between the rows of a rotation matrix and the four numbers a message carries.</summary>
    internal static unsafe class Turns
    {
        /// <summary>Reads the turn from the first three rows of a 4x4 matrix; one that is no rotation counts as none.</summary>
        public static void FromRows(float* m, ref EffectWire.Effect e)
        {
            e.TurnX = e.TurnY = e.TurnZ = 0f;
            e.TurnW = 1f;
            var r = new float[9];
            for (int row = 0; row < 3; row++)
            {
                float a = m[4 * row], b = m[4 * row + 1], c = m[4 * row + 2];
                float length = (float)Math.Sqrt(a * a + b * b + c * c);
                if (!(length > 0.0001f && length < 10000f)) return;
                r[3 * row] = a / length; r[3 * row + 1] = b / length; r[3 * row + 2] = c / length;
            }
            float x, y, z, w, trace = r[0] + r[4] + r[8];
            if (trace > 0f)
            {
                float s = (float)Math.Sqrt(trace + 1f) * 2f;
                w = s / 4f; x = (r[7] - r[5]) / s; y = (r[2] - r[6]) / s; z = (r[3] - r[1]) / s;
            }
            else if (r[0] > r[4] && r[0] > r[8])
            {
                float s = (float)Math.Sqrt(1f + r[0] - r[4] - r[8]) * 2f;
                w = (r[7] - r[5]) / s; x = s / 4f; y = (r[1] + r[3]) / s; z = (r[2] + r[6]) / s;
            }
            else if (r[4] > r[8])
            {
                float s = (float)Math.Sqrt(1f + r[4] - r[0] - r[8]) * 2f;
                w = (r[2] - r[6]) / s; x = (r[1] + r[3]) / s; y = s / 4f; z = (r[5] + r[7]) / s;
            }
            else
            {
                float s = (float)Math.Sqrt(1f + r[8] - r[0] - r[4]) * 2f;
                w = (r[3] - r[1]) / s; x = (r[2] + r[6]) / s; y = (r[5] + r[7]) / s; z = s / 4f;
            }
            if (float.IsNaN(x + y + z + w)) return;
            e.TurnX = x; e.TurnY = y; e.TurnZ = z; e.TurnW = w;
        }

        /// <summary>Writes the turn into the first three rows (their fourth numbers 0).</summary>
        public static void ToRows(EffectWire.Effect e, float* m)
        {
            float x = e.TurnX, y = e.TurnY, z = e.TurnZ, w = e.TurnW;
            float length = (float)Math.Sqrt(x * x + y * y + z * z + w * w);
            if (!(length > 0.1f)) { x = y = z = 0f; w = length = 1f; }
            x /= length; y /= length; z /= length; w /= length;
            m[0] = 1f - 2f * (y * y + z * z); m[1] = 2f * (x * y - w * z); m[2] = 2f * (x * z + w * y); m[3] = 0f;
            m[4] = 2f * (x * y + w * z); m[5] = 1f - 2f * (x * x + z * z); m[6] = 2f * (y * z - w * x); m[7] = 0f;
            m[8] = 2f * (x * z - w * y); m[9] = 2f * (y * z + w * x); m[10] = 1f - 2f * (x * x + y * y); m[11] = 0f;
        }
    }
}
