using System.Collections.Generic;
using MirageNet.Net;

namespace MirageNet.Game
{
    /// <summary>
    /// Who has which command prize on their stage, and who gets it (docs/RE-NOTES.md §27). One of these per game; it knows the
    /// game only through <see cref="IStage"/>, so the tests let several play with each other.
    ///
    /// Every prize belongs to the game whose player dropped it (or whose crate did), and only that game gives it away: to
    /// the first living player who comes close enough on its screen, as the game does alone. The others hear of it when it
    /// is dropped and when it is taken, and show the same. If its owner leaves, the player with the lowest number who is still
    /// there looks after it.
    ///
    /// On the PSP all games listed their prizes in every buffer and waited until everybody had the same list before one
    /// appeared or was taken. The PC folded those buffers to address 0. Reliable messages need no lists and no waiting.
    /// </summary>
    public sealed class PrizeShare
    {
        /// <summary>The command prizes on one game's stage, by the ids of their objects.</summary>
        public interface IStage
        {
            /// <summary>Puts the ids of all prizes there are into <paramref name="ids"/>.</summary>
            void List(List<int> ids);
            /// <summary>Command, place and speed of a prize; its id in a message is left 0.</summary>
            PrizeWire.Drop Look(int prize);
            /// <summary>Makes a prize that nobody can pick up here by coming close. 0: this game can't show it.</summary>
            int Make(PrizeWire.Drop drop);
            /// <summary>Whether this game gives the prize to who comes close.</summary>
            void Guard(int prize, bool on);
            /// <summary>The number of the player it flies to (or did), <see cref="PrizeWire.Nobody"/> for one who is gone, -1 while it lies there.</summary>
            int TakenBy(int prize);
            /// <summary>Lets it fly to a player; to nobody, it disappears.</summary>
            void Give(int prize, byte player);
        }

        /// <summary>
        /// The most that can lie there: everybody's eight commands and what the crates add. Nothing the game does gets there; it is
        /// the limit for what others may put on this stage.
        /// </summary>
        public const int MostPrizes = 0x48;

        private sealed class Prize
        {
            public ushort Id;
            public int Object;
            public byte Owner; // who gives it away: at first the one in its id
            public bool Told;  // that it is taken: nothing is left to say about it
        }

        private readonly List<Prize> _prizes = new List<Prize>();
        private readonly List<int> _there = new List<int>();
        private byte _count;

        /// <summary>Prizes nobody has yet. (The game keeps one for ten seconds after it was taken.)</summary>
        public int Count
        {
            get
            {
                int n = 0;
                foreach (Prize p in _prizes) if (!p.Told) n++;
                return n;
            }
        }

        /// <summary>A new fight, or the end of one: the game clears its stage itself.</summary>
        public void Clear() { _prizes.Clear(); }

        /// <summary>
        /// Once a frame while the fight runs: what there is to tell the others (empty if nothing). <paramref name="me"/> is this
        /// player's number, <paramref name="present"/> has a bit for every number still in the match, this one included.
        /// </summary>
        public PrizeWire.Message Tick(IStage stage, byte me, int present)
        {
            var news = new PrizeWire.Message();
            _there.Clear();
            stage.List(_there);
            for (int i = _prizes.Count - 1; i >= 0; i--)
            {
                Prize p = _prizes[i];
                // (Lying there after it was taken: another one, which got the id of the old one's object. It is news.)
                if (_there.Contains(p.Object) && !(p.Told && stage.TakenBy(p.Object) < 0))
                {
                    _there.Remove(p.Object);
                    if (!p.Told && p.Owner != me && (present >> p.Owner & 1) == 0 && Lowest(present) == me)
                    {
                        p.Owner = me; // its owner left, and somebody has to give it away
                        stage.Guard(p.Object, true);
                    }
                    int who = p.Owner == me && !p.Told ? stage.TakenBy(p.Object) : -1;
                    if (who >= 0) p.Told = Tell(news, p.Id, (byte)who);
                    continue;
                }
                // gone here: taken and over, or it went with the player it flew to
                if (p.Owner == me && !p.Told && !Tell(news, p.Id, PrizeWire.Nobody)) continue;
                _prizes.RemoveAt(i);
            }
            // what is left in the list is new, so this game's own player or crate dropped it
            foreach (int o in _there)
            {
                if (news.Drops.Count >= PrizeWire.Most) break; // the rest in the next frame
                PrizeWire.Drop d = stage.Look(o);
                if (d.Command == 0 || d.Command >= PrizeWire.Commands) continue;
                if (stage.TakenBy(o) >= 0) // left over from before: nothing to share any more
                {
                    _prizes.Add(new Prize { Object = o, Owner = PrizeWire.Nobody, Told = true });
                    continue;
                }
                d.Id = NextId(me);
                _prizes.Add(new Prize { Id = d.Id, Object = o, Owner = me });
                news.Drops.Add(d);
            }
            return news;
        }

        /// <summary>
        /// What the player with the number <paramref name="from"/> tells. After <see cref="Tick"/>, which has to see this game's
        /// own new prizes first. Returns how many prizes could not be shown here.
        /// </summary>
        public int Receive(IStage stage, byte from, PrizeWire.Message m)
        {
            int failed = 0;
            foreach (PrizeWire.Drop d in m.Drops)
            {
                if (PrizeWire.OwnerOf(d.Id) != from || Find(d.Id) != null || Count >= MostPrizes) continue;
                int made = stage.Make(d);
                if (made == 0) { failed++; continue; }
                _prizes.Add(new Prize { Id = d.Id, Object = made, Owner = from });
            }
            foreach (PrizeWire.Take t in m.Takes)
            {
                Prize p = Find(t.Id);
                if (p == null || stage.TakenBy(p.Object) >= 0) continue; // unknown, or on its way already
                stage.Give(p.Object, t.Player);
                p.Told = true;
            }
            return failed;
        }

        private static bool Tell(PrizeWire.Message news, ushort id, byte player)
        {
            if (news.Takes.Count >= PrizeWire.Most) return false; // in the next frame
            news.Takes.Add(new PrizeWire.Take { Id = id, Player = player });
            return true;
        }

        private Prize Find(ushort id)
        {
            foreach (Prize p in _prizes) if (p.Id == id) return p;
            return null;
        }

        private static byte Lowest(int present)
        {
            for (byte n = 0; n < MatchWire.MostMembers; n++) if ((present >> n & 1) != 0) return n;
            return 0xFF;
        }

        private ushort NextId(byte me)
        {
            do if (++_count == 0) _count = 1; while (Find((ushort)(me << 8 | _count)) != null);
            return (ushort)(me << 8 | _count);
        }
    }
}
