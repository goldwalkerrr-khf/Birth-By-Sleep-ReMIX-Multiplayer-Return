using System;
using System.Runtime.InteropServices;
using System.Text;
using MirageNet.Core;

namespace MirageNet.Game
{
    /// <summary>
    /// MirageNet's messages in the game's own windows (docs/RE-NOTES.md §13):
    ///   * the info banner (CInfoWnd, layout info_00): sub_1401B5880(message id) loads a message's text into the
    ///     pointer at 0x150F8B590, which the banner draws a moment later. MirageNet opens it with the lobby's own
    ///     message 0x1C008200 and points that pointer at its own text;
    ///   * the message box (layout iwr_00): sub_1401B4590(type, message id, text, lock, delay, default) takes a raw
    ///     text that replaces the message's (type 1: OK, type 2: Yes/No). After it closes, 0x150F8B3D5 holds the
    ///     cursor: 0 = Yes.
    /// Texts are plain ASCII, which the game's renderer draws directly (its own "(NO DATA)" fallback is ASCII).
    /// Game thread only.
    /// </summary>
    public static unsafe class GameUi
    {
        private const long RvaInfoText = 0x10F8B590;   // char*: the text the info banner draws
        private const long RvaBoxHandle = 0x10F8B3B8;  // int: open message box (0 = none)
        private const long RvaBoxCursor = 0x10F8B3D5;  // byte: Yes/No cursor, 0 = Yes
        private const long RvaBoxState = 0x810910;     // sbyte: box state machine, < 0 = free
        private const uint InfoTemplate = 0x1C008200;  // a lobby message: the banner needs a real one to open
        private const uint BoxTemplate = 0x1C008000;   // a lobby message for the box's text element

        /// <summary>Longest text MirageNet puts in a window (the game formats into 0x200-byte buffers).</summary>
        public const int MaxText = 240;

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void InfoFn(uint message);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int BoxFn(byte type, uint message, IntPtr text, int lockPlayer, float delay, int yesFirst);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte BoolFn();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr LookupFn(uint message, byte line);

        private static InfoFn _info;       // sub_1401B5880
        private static BoxFn _box;         // sub_1401B4490 (-> sub_1401B4590)
        private static BoolFn _menuOpen;   // sub_1403EF360: a terminal or system menu is open
        private static LookupFn _lookup;   // sub_1401B3D80: a loaded message's text, or null

        // Texts must stay valid while a window shows them: a small ring of native buffers, reused in turn.
        private const int Buffers = 8;
        private static readonly IntPtr[] Ring = new IntPtr[Buffers];
        private static int _next;

        private static int _askHandle;
        private static Action<bool> _onAnswer;

        // The pad's lock mask (docs/RE-NOTES.md §13): while any bit is set the game reads every button and stick as
        // released (0x1400ECCD0 and its siblings). Bit 4 is "a menu is open": the menu openers set it and only the
        // menu's close (sub_1403EEF60) clears it, and the lobby's centre circle (sub_14034F8F0) sets it too.
        public const ushort MenuInputLock = 4;
        private static ushort* _inputMask;
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void MaskFn(ushort bits);
        private static MaskFn _clearMask;  // sub_1400ED030: mask &= ~bits

        public static bool Available { get; private set; }

        public static void Install()
        {
            _info = Bind<InfoFn>(0x1B5880, "48 83 EC 28 E8 27 02 00 00 48 8B 0D 78 5B DD 10");
            _box = Bind<BoxFn>(0x1B4490, "80 3D 79 C4 65 00 00 7C 03 33 C0 C3 E9 EF 00 00");
            _menuOpen = Bind<BoolFn>(0x3EF360, "83 3D 39 5C BC 10 00 0F 95 C0 C3");
            _lookup = Bind<LookupFn>(0x1B3D80, "40 53 48 83 EC 20 0F B6 DA 33 D2 03 D9 8D 4A 1A");
            // not cx; and word ptr [rip + rel32], cx; ret: the mask's address comes from the instruction itself
            _clearMask = Bind<MaskFn>(0x0ED030, "66 F7 D1 66 21 0D 62 79 E7 08 C3");
            byte* clear = (byte*)Native.Rva(0x0ED030);
            _inputMask = (ushort*)(clear + 10 + *(int*)(clear + 6));
            for (int i = 0; i < Buffers; i++)
            {
                Ring[i] = Marshal.AllocHGlobal(MaxText + 1);
                *(byte*)Ring[i] = 0;
            }
            Available = true;
        }

        /// <summary>The pad's lock mask (0 = the player's buttons and sticks reach the game).</summary>
        public static ushort InputMask { get { return Available ? *_inputMask : (ushort)0; } }

        /// <summary>A terminal or system menu is open (sub_1403EF360).</summary>
        public static bool MenuOpen { get { return Available && _menuOpen() != 0; } }

        /// <summary>A message box is open or closing.</summary>
        public static bool BoxOpen
        {
            get { return Available && (*(int*)Native.Rva(RvaBoxHandle) != 0 || *(sbyte*)Native.Rva(RvaBoxState) >= 0); }
        }

        /// <summary>
        /// Clears the "menu open" input lock the way the menu's own close does. For a lock nothing will clear: a joiner
        /// in the centre circle has no start question whose close would release it, and without this every button and
        /// stick stays dead, through the match and back in the lobby (2026-12-22 test). Returns true if it was set.
        /// </summary>
        public static bool ReleaseMenuInputLock(string why)
        {
            if (!Available || (*_inputMask & MenuInputLock) == 0) return false;
            _clearMask(MenuInputLock);
            Log.Info("GameUi: released the game's input lock (" + why + ")");
            return true;
        }

        /// <summary>True when nothing would be covered: no message box and no terminal/system menu.</summary>
        public static bool Idle
        {
            get
            {
                if (!Available) return false;
                return *(int*)Native.Rva(RvaBoxHandle) == 0 && *(sbyte*)Native.Rva(RvaBoxState) < 0 && _menuOpen() == 0;
            }
        }

        /// <summary>
        /// A short notice in the game's info banner (it does not stop the player). Only where the lobby's messages are
        /// loaded: the banner opens with one of them, and without it the game would not open a banner for us to fill.
        /// </summary>
        public static bool Info(string text)
        {
            if (!Available || _lookup(InfoTemplate, 0) == IntPtr.Zero) return false;
            IntPtr t = Put(text);
            _info(InfoTemplate);
            *(IntPtr*)Native.Rva(RvaInfoText) = t;
            Log.Info("GameUi: info banner shown (" + Shape(text) + ")");
            return true;
        }

        /// <summary>A message box with an OK button; the player waits until it is closed.</summary>
        public static bool Tell(string text)
        {
            if (!Idle) return false;
            int h = _box(1, BoxTemplate, Put(text), 1, 30f, 0);
            Log.Info("GameUi: message box shown (" + Shape(text) + ")" + (h == 0 ? " - refused" : ""));
            return h != 0;
        }

        /// <summary>
        /// A Yes/No question (Yes selected first). <paramref name="onAnswer"/> runs on the game thread once the player
        /// answers (<see cref="Tick"/>). Returns false if the game could not open the box now.
        /// </summary>
        public static bool Ask(string text, Action<bool> onAnswer)
        {
            if (!Idle || _onAnswer != null) return false;
            int h = _box(2, BoxTemplate, Put(text), 1, 30f, 1);
            if (h == 0)
            {
                Log.Info("GameUi: question refused by the game (" + Shape(text) + ")");
                return false;
            }
            _askHandle = h;
            _onAnswer = onAnswer;
            Log.Info("GameUi: question shown (" + Shape(text) + ")");
            return true;
        }

        /// <summary>True while a question of ours waits for its answer.</summary>
        public static bool Asking { get { return _onAnswer != null; } }

        /// <summary>Every frame: delivers the answer once the question's box has closed.</summary>
        public static void Tick()
        {
            if (_onAnswer == null) return;
            if (*(int*)Native.Rva(RvaBoxHandle) == _askHandle) return;
            bool yes = *(byte*)Native.Rva(RvaBoxCursor) == 0;
            Action<bool> a = _onAnswer;
            _onAnswer = null;
            _askHandle = 0;
            Log.Info("GameUi: question answered " + (yes ? "yes" : "no"));
            try { a(yes); }
            catch (Exception ex) { Log.Error("GameUi: answer handler failed", ex); }
        }

        private static IntPtr Put(string text)
        {
            byte[] b = ToGameText(text);
            IntPtr p = Ring[_next];
            _next = (_next + 1) % Buffers;
            Marshal.Copy(b, 0, p, b.Length);
            *((byte*)p + b.Length) = 0;
            return p;
        }

        /// <summary>
        /// Text the game's renderer can draw: printable ASCII and line breaks, anything else replaced (other players'
        /// names can contain any character), at most <see cref="MaxText"/> bytes. '%' becomes '?' as well, since
        /// docs/RE-NOTES.md §13 shows the game's text setters taking a format argument.
        /// </summary>
        public static byte[] ToGameText(string text)
        {
            if (text == null) text = "";
            var sb = new StringBuilder(Math.Min(text.Length, MaxText));
            foreach (char c in text)
            {
                if (sb.Length >= MaxText) break;
                if (c == '\n') sb.Append('\n');
                else if (c == '%') sb.Append('?'); // no format characters (see above)
                else if (c >= 0x20 && c < 0x7F) sb.Append(c);
                else if (c == '\r' || c == '\t') sb.Append(' ');
                else sb.Append('?');
            }
            return Encoding.ASCII.GetBytes(sb.ToString());
        }

        /// <summary>A player's name as shown in a window: game text, at most 16 characters, never empty.</summary>
        public static string Name(string name)
        {
            string n = Encoding.ASCII.GetString(ToGameText((name ?? "").Replace('\n', ' '))).Trim();
            if (n.Length > 16) n = n.Substring(0, 16);
            return n.Length == 0 ? "Another player" : n;
        }

        /// <summary>Texts can carry player names, so logs only get their length.</summary>
        private static string Shape(string text) { return (text ?? "").Length + " characters"; }

        private static T Bind<T>(long rva, string expected) where T : class
        {
            string[] parts = expected.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            byte* p = (byte*)Native.Rva(rva);
            for (int i = 0; i < parts.Length; i++)
                if (p[i] != Convert.ToByte(parts[i], 16)) throw new InvalidOperationException("function at RVA 0x" + rva.ToString("X") + " does not match");
            return (T)(object)Marshal.GetDelegateForFunctionPointer(Native.Rva(rva), typeof(T));
        }
    }
}
