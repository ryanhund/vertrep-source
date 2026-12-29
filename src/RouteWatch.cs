using System.Collections.Generic;

namespace HelicopterLoading
{
    /// <summary>
    /// Has the player taken the helicopter over? (DESIGN.md §N, "The route during an operation".) Looked at every fixed
    /// tick. While the waypoint on the ship is first, whatever stands behind it is for afterward (a Shift-click, an order
    /// at a later waypoint) and counts as known. When it is no longer first, only a waypoint never seen behind it is a
    /// new order; with none, the waypoint on the ship has merely gone missing, which must not end the operation.
    /// Plain C#, so tests/TransferMathTests can run it.
    /// </summary>
    internal sealed class RouteWatch<T> where T : class
    {
        internal enum State { Ours, Missing, TakenOver }

        private readonly HashSet<T> _known = new HashSet<T>();

        /// <param name="own">The waypoint on the ship.</param>
        /// <param name="first">The first waypoint of the route, null if there is none.</param>
        /// <param name="all">Everything on the route.</param>
        public State Look(T own, T first, IEnumerable<T> all)
        {
            if (first != null && ReferenceEquals(first, own))
            {
                _known.Clear();
                foreach (T t in all) if (t != null) _known.Add(t);
                return State.Ours;
            }
            foreach (T t in all) if (t != null && !ReferenceEquals(t, own) && !_known.Contains(t)) return State.TakenOver;
            return State.Missing;
        }
    }
}
