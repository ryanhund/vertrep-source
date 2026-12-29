using System;
using System.Collections.Generic;
using System.Linq;
using SeaPower;
using UnityEngine;
using HelicopterLoading.Approach;

namespace HelicopterLoading
{
    /// <summary>
    /// One helicopter's transfer with one ship, as a flight-deck job. On a ship with a
    /// helicopter deck it sits in FlightDeck.FlightDeckTasks, so the game ticks it, lists it in
    /// the Flight Deck window and switches "Performing Air Ops" on while it isn't flagged as a
    /// return. On a ship without one, the mod's Runner ticks it and sets the air-ops flag itself.
    /// Steps: Transit, Hold, Approach, Rig, Transfer, Disconnect, Depart, Finish (DESIGN.md §F).
    /// The game flies the helicopter for as long as it can, steered by the mod (Pilot): to the
    /// ship, round the holding pattern and in to the approach gate. From the gate to the end of
    /// Depart the mod carries it along a path fixed to the ship (Carry), with the helicopter
    /// keeping control, because the game's own flight can't hold a spot over a moving deck.
    /// However a job ends, Cleanup() runs (DESIGN.md §K).
    /// </summary>
    internal sealed class HoverJob : FlightDeckTask
    {
        public readonly Helicopter Helo;
        public readonly ObjectBase Ship;
        public TransferRequest Req;            // switches to a Refuel request during a bingo refuel stop (ResumeReq holds the rest)
        public readonly FlightDeck Deck;      // null on a ship without a helicopter deck
        public readonly ShipCaps ShipCaps;
        public readonly HeloCaps HeloCaps;
        public readonly int Id;
        private static int _nextId = 1;

        public bool Done;
        public bool Interrupted;
        public bool ShipLost;
        public bool Attached;                 // on the hover point, from Rig to Disconnect
        public bool PastHold;                 // Approach or later (the diagnostic log's hover distance)
        public bool AirOps;                   // deckless ships: the mod holds _performingAirOps on
        public bool FromWaypoint;
        public PatrolZone SarZone;            // a SAR diversion: the zone to rejoin afterward (Sar)
        public bool FromAutoSar;              // diverted from the Automatic SAR mod: carry on with it afterward (AutoSar)
        /// <summary>
        /// The waypoint that draws the route line to the ship: the order's own waypoint for a
        /// waypoint order, or the mod's HL_Ship waypoint for a direct order. Removed when the job ends.
        /// </summary>
        public VisualActionTask DisplayTask;
        public string StepName = "";
        public double NextDiagAt;

        // Progress
        public int Moved, Total;
        public float FuelTaken;

        // A fast rope onto the ship (DESIGN.md §N "Roping onto a ship"): the rope's times (read by the visuals and, for a
        // trigger, by FastRope's hook), where it goes, and the ship's route as it was when the helicopter was released.
        internal bool IsRope => Req != null && Req.Kind == TransferKind.FastRope;
        public RopeJob Rope;
        internal RopeSpot RopeSpot;
        /// <summary>The ship was given new waypoint orders with the rope out: the rope was broken off (the order log says so).</summary>
        internal bool ShipBrokeOff;
        private readonly HashSet<VisualActionTask> _shipKnown = new HashSet<VisualActionTask>();

        internal Vector3 HoverLocal;
        internal float HoverHeading;
        internal Vector3 SpotLocal;                // the transfer spot on deck (recovery point or HoverSpot), ship frame, before any offset
        internal bool HasSpot;
        // HIFR side station (Settings.HifrSideStation, DESIGN.md "HIFR, where the helicopter sits"): set from the
        // start of the move out until the helicopter is back over the spot.
        internal bool SideUsed;
        internal Vector3 SideLocal;
        // Read by the visuals only (TransferVisuals.cs); nothing here steers the job.
        internal double StepStartedAt;
        internal float TimedSeconds;
        internal double RigStartedAt = -1;         // HIFR hookup: when it began, how long it takes, and how far the line travels (m),
        internal float RigSeconds, RigTravelM;     // so the move to the side station can start while the hose is still rising
        internal double RigEndsAt => RigStartedAt < 0 ? 0 : RigStartedAt + RigSeconds;
        internal double PersonClock;
        internal float PersonSeconds;
        internal object Visual;
        // The approach (0.4.0, ApproachRuntime.cs): the choreography's points and the final line.
        internal Vector3 StandoffLocal, LevelLocal;
        internal double ApproachBearing = 180.0;   // relative bearing the final comes from (180 = astern)
        internal double LevelBackM, LateralM;
        /// <summary>A fast rope in and out on one straight line over the spot (RopeSpot.Straight), no stop beside the ship. Never a hoist: those keep their own approach and departure on every ship (owner, 15 Dec).</summary>
        internal bool StraightWay;
        /// <summary>How far it climbs before flying off the way it leaves (OutDeg), from the hover height, m.</summary>
        internal float ClimbM;
        /// <summary>Relative bearing it leaves toward: on ahead until DeparturePath turns it toward where it goes next.</summary>
        internal float OutDeg;
        /// <summary>On the departure leg of a straight way or a rope: the nose turns to HoverHeading at a hover turn's rate and stays there (Carry).</summary>
        internal bool Leaving;
        /// <summary>Cleanup has run: the game flies the helicopter again, though the job may end a tick later.</summary>
        internal bool HandedBack;
        /// <summary>Over the ship or close by it, carried: an order now waits until it is clear (Controller.BeginOrQueue).</summary>
        internal bool CloseBy => !HandedBack && !Done && (Attached || StepName == "Depart" || StepName == "Breakaway" || CloseIn);
        /// <summary>On a straight way in and within 150 m of the spot: it flies on over the ship to get clear, instead of stopping where it is.</summary>
        internal bool CloseIn => StraightWay && StepName == "Approach" && (Carry.Active || (FinalCarry != null && FinalCarry.Active)) && HoverGeometry.DistanceToHover(this) < 150f;
        internal FinalFrame Frame;
        internal LineUpPilot LinePilot;
        internal FinalCarry FinalCarry;
        internal bool LinePilotActive;             // the game is flying the line-up (postfix and prefix use this)
        internal ApproachSettings Design => ApproachSettings.Default;
        internal float SavedAltitude;         // the altitude setting before the job, put back when it ends
        internal readonly Carry Carry;
        internal readonly TowedSuppress Towed = new TowedSuppress();   // MAD and dipping sonar kept in during the job (TowedSuppress.cs)
        internal readonly Pilot Pilot;
        private string _lastStatus;                       // the order text this job last set
        private string _lastInfo;
        private bool _inHoldingQueue;
        private bool _savedRaftPickup = true;
        private bool _raftPickupSaved;
        internal bool SavedWinchesterCheck = true;

        private readonly FinishState _finish;

        /// <param name="fromWaypoint">The order's own waypoint for a waypoint order, else null.
        /// Set here, not by an object initializer: the constructor enters Transit, whose
        /// ShowRouteToShip must already know (test 5: an initializer ran too late, so a waypoint
        /// order's route was replaced by HL_Ship, so any helicopter lost its later waypoints).</param>
        public HoverJob(Helicopter helo, ObjectBase ship, TransferRequest req,
            VisualActionTask fromWaypoint = null, bool winchesterCheck = false, PatrolZone sarZone = null,
            Trigger ropeTrigger = null, int ropeTotal = 0)
        {
            Id = _nextId++;
            FromWaypoint = fromWaypoint != null;
            DisplayTask = fromWaypoint;
            SavedWinchesterCheck = winchesterCheck;
            SarZone = sarZone;
            Helo = helo;
            Ship = ship;
            Req = req;
            ShipCaps = Capabilities.Ship(ship);
            HeloCaps = Capabilities.Helo(helo);
            // A fast rope never goes through the ship's flight deck: the ship isn't put into air ops, so it can still
            // be given orders (owner, 11 Dec), and it may not be the helicopter's own side's ship at all.
            Deck = req.Kind == TransferKind.FastRope ? null : HoverGeometry.HelicopterDeck(ship);
            if (req.Kind == TransferKind.FastRope)
            {
                RopeSpot = RopeSpots.For(ship, helo);
                Rope = RopeJob.ForShip(helo, ship, this, ropeTrigger, ropeTotal > 0 ? ropeTotal : helo.EmbarkedGroundPersonnel, HeloCaps);
                FastRope.Jobs.Add(Rope);
            }
            Carry = new Carry(this);
            Pilot = new Pilot(this);
            SavedAltitude = helo.DesiredAltitude.Value;

            _flightDeck = Deck;
            _ltp = new LaunchTaskParameters();
            Vehicle = helo;
            FlightDeckTaskLabel = Text.Get(req.IsFuel ? "TaskTypeHIFR" : req.Kind == TransferKind.FastRope ? "TaskTypeFastRope" : "TaskTypeHoist", helo);
            AircraftType = helo._obp._defaultName;
            Squadron = helo.DisplayNameShort;
            CrewSkill = helo._crew != null ? helo._crew.OverallSkill : ObjectBase.CrewSkill.Green;
            _startTime = GameTime.missionElapsedTime;

            _stateMachine = new StateMachine();
            var transit = new TransitState(this);
            var hold = new HoldState(this);
            var approach = new ApproachState(this);
            var rig = new TimedHoverState(this, rigging: true);
            var transfer = new TransferState(this);
            var sideOut = new SideOutState(this);
            var sideBack = new SideBackState(this);
            var disconnect = new TimedHoverState(this, rigging: false);
            var depart = new DepartState(this);
            var rope = new RopeState(this);
            var breakaway = new BreakawayState(this);
            _finish = new FinishState(this);

            // Air ops halted on the ship (beta 261130 on, the Flight Deck window's switch; DESIGN.md §K "Air ops halted").
            // Over the deck: break away at once, then hold. Still coming in: wave off and hold. Added first, so these win.
            foreach (IState over in new IState[] { rig, sideOut, transfer, sideBack, disconnect })
                At(over, breakaway, () => BreakawayWanted);
            At(breakaway, _finish, () => breakaway.Finished && (Interrupted || TransferComplete || ShipLost));
            At(breakaway, hold, () => breakaway.Finished);
            At(approach, hold, () => WaveOffWanted && !Interrupted);
            // Close in on a straight way in: on over the ship first (both for the ship turning and for a new order).
            At(approach, breakaway, () => BreakawayWanted && !Interrupted);
            At(approach, depart, () => Interrupted && !ShipLost && CloseIn);
            At(transit, hold, () => transit.Finished);
            At(hold, approach, () => hold.Released);
            // A fast rope: from the hover straight to the rope, and from the rope to the departure.
            At(approach, rope, () => approach.Finished && IsRope);
            At(rope, depart, () => rope.Finished);
            At(approach, rig, () => approach.Finished);
            // HIFR side station: after the hookup, out to the side; back over the spot before the de-rig.
            // The move starts once the hose is a quarter of the way up (rig.SideMoveReady), not when it's all the way up:
            // from over the spot the hose would reach the door through the fuselage (flags 5 and 6, 21 Nov).
            // Bingo refuel stop (DESIGN.md §K): from the transfer straight to the fuel rig, and after its
            // de-rig back to the rig for the rest of the transfer. Added first: transitions are tried in order.
            At(transfer, rig, () => FuelStopStarting);
            At(disconnect, rig, () => disconnect.Finished && ResumePending);
            At(rig, sideOut, () => (rig.Finished || rig.SideMoveReady) && WantsSideStation);
            At(rig, transfer, () => rig.Finished && !WantsSideStation);
            At(sideOut, transfer, () => sideOut.Finished);
            At(transfer, sideBack, () => (transfer.Finished || Interrupted) && SideUsed);
            At(transfer, disconnect, () => transfer.Finished && !SideUsed);
            At(sideBack, disconnect, () => sideBack.Finished);
            // Interrupted before the helicopter is attached: nothing to unhook.
            At(transit, _finish, () => Interrupted);
            At(hold, _finish, () => Interrupted);
            At(approach, _finish, () => Interrupted);
            // Attached: always unhook first.
            At(rig, disconnect, () => Interrupted);
            At(sideOut, sideBack, () => Interrupted);
            At(transfer, disconnect, () => Interrupted && !SideUsed);
            At(disconnect, depart, () => disconnect.Finished);
            At(depart, _finish, () => depart.Finished);
            AtAny(_finish, () => !Done && (Helo == null || Helo.IsDestroyed));
            _stateMachine.setState(transit);
        }

        // ---- Air ops halted (DESIGN.md §K "Air ops halted") -----------------------------------

        /// <summary>The player has halted air operations on the ship's deck (always false without a deck or the switch).</summary>
        internal bool Halted => HaltDeck != null && !Compat.AirOpsAllowed(HaltDeck);
        /// <summary>The deck whose halt switch this job obeys: its own, or on a ship with a deck for airplanes only, that one. None for a fast rope.</summary>
        private FlightDeck HaltDeck => Deck ?? (IsRope ? null : Ship?._obp?._flightDeck);
        /// <summary>Set when the halt catches the helicopter over the deck; the breakaway step clears it.</summary>
        internal bool BreakawayWanted;
        /// <summary>Set when the halt catches the helicopter on its approach; the hold clears it.</summary>
        internal bool WaveOffWanted;
        /// <summary>The transfer itself is over (all moved, or full of fuel): after a breakaway the job ends instead of holding.</summary>
        internal bool TransferComplete;
        /// <summary>People moved before a breakaway, for the order log at the end (Moved restarts with each Transfer step).</summary>
        internal int MovedEarlier;
        /// <summary>Counts breakaways; the visuals drop the hose and the person on the hook when it changes.</summary>
        internal int BreakawaySeq;
        /// <summary>The breakaway caught a person on the hook: they drop to the deck (visuals) and count as on the ship.</summary>
        internal bool DropPerson;

        /// <summary>Breaking away now (the ship is held in air ops meanwhile, Patches.FlightDeckUpdatePostfix), for 10 s at most.</summary>
        internal bool InBreakaway => BreakawayWanted || (StepName == "Breakaway" && GameTime.missionElapsedTime - StepStartedAt < 10.0);

        private static readonly HashSet<string> OverDeckSteps = new HashSet<string> { "Rig", "Side station", "Transfer", "Back over the spot", "Disconnect" };

        /// <summary>
        /// Once a fixed tick, before the step's own tick: has the player halted air ops? The game frees the ship at
        /// once (FlightDeck.OnUpdate drops _performingAirOps), so an emergency gets no more than a few seconds:
        /// over the deck, the helicopter lets go of everything and climbs clear; on the approach, it waves off.
        /// Both then hold, and carry on when air ops are allowed again.
        /// </summary>
        internal void CheckHalt()
        {
            if (HaltDeck == null || Done || Interrupted || BreakawayWanted || WaveOffWanted) return;
            if (StepName == "Approach") { if (Halted) WaveOff(); return; }
            if (OverDeckSteps.Contains(StepName) && Halted) StartBreakaway();
        }

        private void WaveOff()
        {
            WaveOffWanted = true;
            Diag.Event(this, "air ops halted: waving off to hold");
            Safe(Pilot.Stop);
            LinePilotActive = false;
            Safe(() => FinalCarry?.Release());
            Safe(Detach);
            Safe(ReleaseSpot);
            Safe(Towed.End);
            HasSpot = false;
        }

        /// <summary>The carry takes over from the slowdown on the final, at the speed it has.</summary>
        internal void CarryFromFinal()
        {
            if (Carry.Active || FinalCarry == null || !FinalCarry.Active) return;
            FinalCarry.Active = false;
            Carry.Begin();
        }

        private void StartBreakaway()
        {
            BreakawayWanted = true;
            BreakawaySeq++;
            DropPerson = false;
            if (StepName == "Transfer" && !Req.IsFuel && PersonSeconds > 0f && Moved < Total)
            {
                // Someone on the hook? The visuals' own frame if they're drawn, else the same hoist timing.
                bool onHook = Visual is HoistVisual hv ? hv.Frame.Rider
                    : TransferMath.Person(PersonClock / PersonSeconds, Req.Kind == TransferKind.LoadPassengers).Rider;
                if (onHook)
                {
                    DropPerson = true;
                    // They let go and land on the deck: back on the ship for a load; delivered for an unload.
                    if (Req.Kind != TransferKind.LoadPassengers && TransferStepMoveOne()) Moved++;
                    Diag.Event(this, Req.Kind == TransferKind.LoadPassengers ? "the person on the hook drops back to the deck"
                                                                             : $"the person on the hook drops to the deck (moved {Moved}/{Total})");
                }
            }
            int remaining = Req.IsFuel ? (Compat.Fuel(Helo) >= Compat.MaxFuel(Helo) - 0.5f ? 0 : 1) : Math.Max(0, Total - Moved);
            if (StepName == "Disconnect" || remaining <= 0) TransferComplete = true;
            if (!Req.IsFuel && Req.Count > 0) Req.Count = Math.Max(0, Req.Count - Moved);
            MovedEarlier += Moved;
            Moved = 0;
            Diag.Event(this, "air ops halted: breaking away" + (TransferComplete ? " (transfer finished)" : $" ({(Req.IsFuel ? "refueling" : remaining + " to go")} afterward)"));
        }

        /// <summary>One person across now (the breakaway's drop), as the transfer step moves them.</summary>
        private bool TransferStepMoveOne()
        {
            switch (Req.Kind)
            {
                case TransferKind.UnloadSurvivors:
                    if (Eligibility.Survivors(Helo) <= 0) return false;
                    Helo._obp.CurrentTransportedOnBoard.Value -= 1;
                    return true;
                case TransferKind.UnloadPassengers:
                    return Troops.MoveOne(Helo, Ship, Req.DetachmentId, Req.DetachmentName);
            }
            return false;
        }

        /// <summary>
        /// Up and clear at once (an emergency, owner 30 Nov: "10 seconds tops"): a quick climb of 20 m, which takes it
        /// above the 100 ft under which ships steer to avoid helicopters, then out and back from the ship to 35 m above
        /// where it was, briskly. From there the game flies it to the hold.
        /// </summary>
        internal List<Carry.Point> BreakawayPath()
        {
            if (StraightWay) return DeparturePath();
            Vector3 here = Carry.CurrentLocal;
            float tr = (float)((ApproachBearing + 180.0) * Mathf.Deg2Rad);
            Vector3 back = -new Vector3(Mathf.Sin(tr), 0f, Mathf.Cos(tr));          // toward where the final came from (astern for 180), as DeparturePath
            float side = Mathf.Abs(here.x) > HoverGeometry.MetersToModel(1f) ? Mathf.Sign(here.x) : -1f;
            Vector3 outward = (back + new Vector3(side, 0f, 0f)).normalized;
            Vector3 up = Vector3.up * HoverGeometry.MetersToModel(10f);
            return new List<Carry.Point>
            {
                new Carry.Point { Name = "breakaway up", Local = here + up * 2f, LegKnots = 14f, Accel = 3f, Dwell = -1f, PassMeters = 3f },
                new Carry.Point { Name = "breakaway clear", Local = here + up * 3.5f + outward * HoverGeometry.MetersToModel(60f), LegKnots = 30f, Accel = 2.5f, Dwell = -1f, PassMeters = 5f },
            };
        }

        // ---- Bingo fuel (DESIGN.md §K "Bingo fuel during a job") ------------------------------

        /// <summary>The rest of a passenger or survivor transfer, resumed after a bingo refuel stop (null: nothing left).</summary>
        internal TransferRequest ResumeReq;
        /// <summary>A bingo refuel stop is under way: Req is a Refuel request for now.</summary>
        internal bool FuelStop;
        /// <summary>Set when the transfer hands over to the refuel rig; cleared by the rig.</summary>
        internal bool FuelStopStarting;
        /// <summary>Set when the refuel stop's de-rig ends; the job rigs again for the rest of the transfer.</summary>
        internal bool ResumePending;
        /// <summary>0 none; 1 refuel here after the person on the hoist; 2 leave after the person on the hoist.</summary>
        internal int BingoAction;
        /// <summary>Set at cleanup: from then on the game's own bingo state acts normally again.</summary>
        internal bool BingoReleased;
        private double _bingoCheckAt;

        /// <summary>The game's own bingo test (Helicopter state machine, BingoFuel): in flight, fuel limited, a recovery destination, RangeOnMap under 0.1.</summary>
        internal bool IsBingo() =>
            Helo != null && !Helo.IsDestroyed && Helo._isInFlight && !Helo._unlimitedFuel
            && Helo.VirtualRecovery.HasDestination && Helo.RangeOnMap.Value < 0.1f;

        /// <summary>
        /// While a job holds the helicopter the mod owns the bingo call (the game's own bingo state is
        /// kept from acting, Patches.BingoEnterPrefix). About once a second: a refuel needs nothing; a
        /// passenger or survivor job still on its way ends and hands back to the game's bingo; one
        /// hovering refuels here if the ship can, then carries on, or finishes the person on the hoist
        /// and leaves.
        /// </summary>
        internal void CheckBingo()
        {
            if (Done || Interrupted || BingoAction != 0 || Req.IsFuel) return;
            double now = GameTime.missionElapsedTime;
            if (now < _bingoCheckAt) return;
            _bingoCheckAt = now + 1.0;
            if (!IsBingo()) return;
            switch (StepName)
            {
                case "Transit":
                case "Hold":
                case "Approach":
                    Abort("bingo fuel");
                    break;
                case "Rig":
                case "Transfer":
                    BingoAction = Eligibility.ShipServes(Ship, Helo, TransferKind.Refuel) ? 1 : 2;
                    Diag.Event(this, BingoAction == 1 ? "bingo fuel: refueling here after the person on the hoist"
                                                      : "bingo fuel: this ship can't refuel it; leaving after the person on the hoist");
                    break;
            }
        }

        /// <summary>Switches a passenger or survivor transfer to refueling, keeping what's left for afterward.</summary>
        internal void StartFuelStop(int remaining)
        {
            ResumeReq = remaining > 0
                ? new TransferRequest { Kind = Req.Kind, DetachmentId = Req.DetachmentId, DetachmentName = Req.DetachmentName, Count = remaining }
                : null;
            Req = new TransferRequest { Kind = TransferKind.Refuel };
            FuelStop = true;
            FuelStopStarting = true;
            BingoAction = 0;
            FlightDeckTaskLabel = Text.Get("TaskTypeHIFR", Helo);
            Diag.Event(this, $"bingo refuel stop ({remaining} left to transfer afterward)");
        }

        /// <summary>After the refuel stop's de-rig: back to the transfer that was interrupted.</summary>
        internal void EndFuelStop()
        {
            FuelStop = false;
            if (ResumeReq == null || Interrupted || ShipLost) { ResumeReq = null; return; }
            Req = ResumeReq;
            ResumeReq = null;
            ResumePending = true;
            FlightDeckTaskLabel = Text.Get("TaskTypeHoist", Helo);
            Diag.Event(this, "refuel stop done; resuming the transfer");
        }

        /// <summary>At cleanup: let the game's bingo state act again; if it's still low, the game's own check sends it home once.</summary>
        private void ReleaseBingo()
        {
            BingoReleased = true;
            if (Helo != null && !Helo.IsDestroyed && Helo.StateMachine?.CurrentStateName == "BingoFuel")
            {
                Helo.StateMachine.SetStateByName("Default");
            }
        }

        // ---- Control from outside -----------------------------------------------------------

        /// <summary>
        /// The player ended this fast rope, in whatever step: the trigger it counts for doesn't take the helicopter
        /// again until it has left the circle or is ordered to rope again. Until 15 Dec only a rope already over the
        /// deck did this, so the trigger undid every right-click while it held or was on its approach.
        /// </summary>
        internal void TurnTriggerAway()
        {
            if (!IsRope || Interrupted || Done || Rope == null || Rope.Completed || Rope.Trigger == null) return;
            FastRope.Decline(Rope.Trigger, Helo);
            Diag.Event(this, $"the player's order stands: trigger {Rope.Trigger.Name} is refused until it leaves the circle");
        }

        public void Abort(string why)
        {
            if (Interrupted || Done) return;
            Diag.Event(this, "interrupted: " + why);
            Interrupted = true;
        }

        /// <summary>
        /// Ends the job right now, without the Disconnect delay: the deck dropped it, a new order
        /// replaced it, a step failed, or a unit is gone. Runs the full cleanup.
        /// </summary>
        public void EndNow(string why)
        {
            if (Done) return;
            Diag.Event(this, "ended now: " + why);
            Interrupted = true;
            Cleanup(depart: false);
            Done = true;
            if (Deck != null)
            {
                try { Deck.removeFlightDeckTask(this, delayed: true); } catch { }
            }
            Controller.Remove(this);
            Report();
        }

        /// <summary>A step threw: log it, clean up and end the job, so the game's own update loop is never broken.</summary>
        internal void Fail(string where, Exception ex)
        {
            Log.Error($"job {Id} ({Helo?.getUIDAndName()}) failed in {where}; ended. {ex}");
            try { EndNow("failed in " + where); }
            catch (Exception ex2) { Log.Error("cleanup after failure also failed: " + ex2.Message); Done = true; Controller.Remove(this); }
        }

        // ---- Text --------------------------------------------------------------------------

        /// <summary>Sets the helicopter's order text, and the Flight Deck window's Information text, only when they change.</summary>
        internal void SetStatus(string status, string info)
        {
            if (Helo != null && status != null && status != _lastStatus)
            {
                _lastStatus = status;
                Helo.CurrentOrderText.Value = status;
            }
            if (info != null && info != _lastInfo)
            {
                _lastInfo = info;
                Info = info;
            }
        }

        /// <summary>
        /// Puts back the game's own default order text, as its Default helicopter state does on
        /// entry, but only if the text is still the one this job set.
        /// </summary>
        private void ClearStatus()
        {
            if (Helo != null && _lastStatus != null && Helo.CurrentOrderText.Value == _lastStatus)
            {
                Helo.CurrentOrderText.Value = Singleton<LanguageResourceHandler>.Instance.getText("Status", "Default");
            }
            _lastStatus = null;
        }

        // ---- Interrupts --------------------------------------------------------------------

        /// <summary>
        /// Runs every fixed tick in every step before Disconnect: has the player given another
        /// order, or is the ship gone? The game never blocks player orders during a landing, and
        /// neither does the mod; it just notices them here (DESIGN.md §G).
        /// </summary>
        internal void CheckInterrupt(bool attached)
        {
            if (Interrupted || Done) return;
            if (!Eligibility.ShipAlive(Ship))
            {
                ShipLost = true;
                Abort("ship lost");
                return;
            }
            Order o = Helo.CurrentOrder.Value;
            if (o != null && o.OrderType != Order.Type.None)
            {
                // Bingo fuel issues its own return-to-base order. While the job is bringing fuel,
                // undo it as the game's KillAircraft does, instead of breaking off the refueling.
                if (Req.IsFuel && o.OrderType == Order.Type.ReturnToBase && Helo.StateMachine.CurrentStateName == "BingoFuel")
                {
                    Controller.ClearBingo(Helo);
                    Diag.Event(this, "bingo fuel return-to-base ignored while refueling");
                    return;
                }
                if (o.OrderType == Order.Type.ReturnToBase && Helo.StateMachine.CurrentStateName == "Winchester")
                {
                    Helo.StateMachine.SetStateByName("Default");
                    Helo.setOrder(Order.Type.None, (ObjectBase)null, false);
                    Diag.Event(this, "winchester return-to-base ignored during the transfer");
                    return;
                }
                TurnTriggerAway();
                Abort("new order " + o.OrderType);
                return;
            }
            if (_tookOver || RouteTakenOver()) { TurnTriggerAway(); Abort("new waypoint"); }
        }

        private float _shipHeadingKnown;
        private double _shipOffCourseSince = -1.0;

        /// <summary>
        /// The ship is turning, whoever told it to: off its ordered course for two seconds, or 6 degrees off the heading
        /// it had when the helicopter was released to it. A turn onto a waypoint it already had counts as much as a new
        /// order (owner's play of 11 Dec: the helicopter followed the minesweeper round a turn in its route).
        /// </summary>
        internal bool ShipTurning()
        {
            if (Ship == null) return false;
            double now = GameTime.missionElapsedTime;
            bool off = false;
            try { off = !Ship.OnCourse; } catch { }
            if (!off) _shipOffCourseSince = -1.0;
            else if (_shipOffCourseSince < 0) _shipOffCourseSince = now;
            if (off && now - _shipOffCourseSince >= 2.0) return true;
            return Mathf.Abs(Mathf.DeltaAngle(Ship.transform.eulerAngles.y, _shipHeadingKnown)) > 6f;
        }

        /// <summary>The ship's route as it is now counts as known; a waypoint added later is a new order to the ship.</summary>
        internal void SnapshotShipRoute()
        {
            _shipHeadingKnown = Ship != null ? Ship.transform.eulerAngles.y : 0f;
            _shipOffCourseSince = -1.0;
            _shipKnown.Clear();
            if (Ship?._userRoot == null) return;
            foreach (ITaskViewModel vm in Ship._userRoot.TaskViewModels) if (vm?.Task != null) _shipKnown.Add(vm.Task);
        }

        /// <summary>
        /// The ship has a waypoint it didn't have when the helicopter was released to it: its crew (the player, another
        /// player, or the game steering it) has given it new orders. That ends a fast rope (owner, 11 Dec: the ship
        /// isn't in air ops, so it can always be ordered away, and the rope only works while it keeps its course).
        /// </summary>
        internal bool ShipRouteChanged()
        {
            if (Ship?._userRoot == null) return false;
            foreach (ITaskViewModel vm in Ship._userRoot.TaskViewModels)
            {
                VisualActionTask t = vm?.Task;
                if (t != null && !_shipKnown.Contains(t)) return true;
            }
            return false;
        }

        private readonly RouteWatch<VisualActionTask> _route = new RouteWatch<VisualActionTask>();
        private float _altitudeOnRoute = float.NaN;
        private int _restored;
        /// <summary>The job is taking its own waypoint off the route (Patches.DeleteTaskPrefix logs anybody else doing it).</summary>
        internal bool RemovingOwn;

        private RouteWatch<VisualActionTask>.State LookAtRoute() =>
            _route.Look(DisplayTask, WaypointOrders.FirstWaypoint(Helo), Helo._userRoot.TaskViewModels.Select(vm => vm?.Task));

        /// <summary>
        /// The player right-clicked somewhere else (the game clears the route first) or something gave the helicopter
        /// another task before the waypoint on the ship. Waypoints after it are for afterward (a Shift-click,
        /// Patches.MapClickPrefix; owner, 15 Dec). The waypoint on the ship gone missing isn't a new order (WatchRoute).
        /// </summary>
        private bool RouteTakenOver() => DisplayTask != null && Helo?._userRoot != null && LookAtRoute() == RouteWatch<VisualActionTask>.State.TakenOver;

        /// <summary>
        /// Every fixed tick, in every step: puts the waypoint on the ship back if it has gone missing, and the altitude
        /// setting the next waypoint took meanwhile (owner's play of 15 Dec: it went at the hand-over on the final, and
        /// the refueling was called off). Until 0.5.6 nothing noticed, and the operation went on without it.
        /// </summary>
        internal void WatchRoute()
        {
            if (DisplayTask == null || Helo?._userRoot == null || Done || HandedBack || _tookOver) return;
            switch (LookAtRoute())
            {
                case RouteWatch<VisualActionTask>.State.Ours: _altitudeOnRoute = Helo.DesiredAltitude.Value; return;
                case RouteWatch<VisualActionTask>.State.TakenOver: _tookOver = true; return;   // CheckInterrupt ends it
            }
            if (Helo.CurrentOrder.Value != null && Helo.CurrentOrder.Value.OrderType != Order.Type.None) return;   // and so for an order
            if (!Eligibility.ShipAlive(Ship) || _restored >= 20) return;
            _restored++;
            Diag.Event(this, $"the waypoint on the ship has gone from the route: put back ({_restored})");
            VisualActionTask selected = Helo._userRoot.SelectedTask;
            GoToRelativePoint task = WaypointOrders.ShipTask(Helo, Ship, "HL_Ship", reachable: false, height: SavedAltitude);
            Helo._userRoot.AddTaskNow(task);
            DisplayTask = task;
            if (selected != null) foreach (ITaskViewModel vm in Helo._userRoot.TaskViewModels) if (vm != null) vm.Selected = vm.Task == selected;
            if (!float.IsNaN(_altitudeOnRoute)) Helo.DesiredAltitude.Value = _altitudeOnRoute;
        }

        /// <summary>
        /// Sets up the route line to the ship (DESIGN.md §F step 1). A direct order replaces the
        /// helicopter's route with one waypoint on the ship, HL_Ship. It's a station waypoint
        /// (unreachable), which the game never completes, so the line stays until the job ends.
        /// A waypoint order keeps the whole route, with the order's own waypoint on the ship.
        /// A fast rope for a trigger keeps the rest of the route too, as one over land does.
        /// The order's own waypoint becomes one the game never completes, so it stays until the job ends.
        /// </summary>
        internal void ShowRouteToShip()
        {
            if (Helo._userRoot == null) return;
            if (FromWaypoint && WaypointOrders.InRoute(Helo, DisplayTask))
            {
                DisplayTask._isReachable = false;
                return;
            }
            bool keep = FromWaypoint || (Rope != null && Rope.Trigger != null);
            if (!keep) Helo.RemoveWaypoints();
            else if (!FromWaypoint)
            {
                // The waypoint that brought it here is done with; the rest is flown afterward.
                VisualActionTask first = WaypointOrders.FirstWaypoint(Helo);
                if (first != null && first.WaypointPosition.GetDistance(Ship._geoPosition) < 1f * HoverGeometry.WorldUnitsPerNm) Helo._userRoot.DeleteTask(first);
            }
            GoToRelativePoint task = WaypointOrders.ShipTask(Helo, Ship, "HL_Ship", reachable: false, height: SavedAltitude);
            if (keep) Helo._userRoot.AddTaskNow(task);
            else Helo._userRoot.AddTask(task);
            DisplayTask = task;
        }

        /// <summary>Removes the waypoint on the ship, if it's still there. Player waypoints and the rest of a route stay.</summary>
        private void RemoveOwnWaypoints()
        {
            if (Helo?._userRoot == null || DisplayTask == null) return;
            // The waypoint on the ship keeps this off. A next waypoint that already ran (WatchRoute) doesn't set it again.
            Helo._isCurrentWaypointReachable = true;
            foreach (ITaskViewModel vm in Helo._userRoot.TaskViewModels)
            {
                if (vm?.Task == DisplayTask) { RemovingOwn = true; try { Helo._userRoot.DeleteTask(DisplayTask); } finally { RemovingOwn = false; } break; }
            }
            DisplayTask = null;
        }

        internal void RefreshSpotClaim()
        {
            if (_recoveryPoint != null) _recoveryPoint._lastUsageStartTime = GameTime.missionElapsedTime;
        }

        // ---- Cleanup (DESIGN.md §K) ----------------------------------------------------------

        /// <summary>
        /// Runs however the job ends. Leaves the helicopter a normal helicopter and the ship as
        /// the game expects. Each part is guarded so one failure can't stop the rest.
        /// </summary>
        internal void Cleanup(bool depart)
        {
            Safe(LeaveQueues);
            Safe(ReleaseSpot);
            Safe(() => Rope?.EndForOwner(vanish: !(Rope.Completed || Rope.Aborting) || FastRope.Now < Rope.LetGoAt));
            Safe(Pilot.Stop);
            LinePilotActive = false;
            Safe(() => FinalCarry?.Release());
            Safe(Detach);
            _tookOver |= PlayerTookOver();
            Safe(RemoveOwnWaypoints);
            bool alive = Helo != null && !Helo.IsDestroyed;
            // Waypoints left: the rest of a waypoint order's route, or what the player added with Shift meanwhile. They
            // come before anything the mod would do with the helicopter next.
            bool queued = alive && !_tookOver && Helo.GetNumberOfWaypoints() > 0;
            bool backToAutoSar = FromAutoSar && alive && !_tookOver && !queued;   // before Departure adds the mod's own waypoints
            if (FromAutoSar && alive && !backToAutoSar) Diag.Global($"Automatic SAR: {Helo.getUIDAndName()} given a new order, not handed back");
            FromAutoSar = false;
            if (queued) Diag.Event(this, $"route continues ({Helo.GetNumberOfWaypoints()} waypoints)");
            else if (SarZone != null && alive && !_tookOver && !HandedBack)
            {
                // A SAR diversion goes back to its zone, which gives it a new raft (or, still
                // full because the ship was lost, sends it home).
                Safe(RejoinZone);
            }
            else if (depart && alive && !ShipLost)
            {
                Safe(Departure);
            }
            HandedBack = true;
            if (backToAutoSar)
            {
                // Later, once this job is over (AfterTransfer waits for that: Finish is entered a tick after Depart).
                HoverJob job = this;
                Helicopter h = (Helicopter)Helo;
                Controller.BeginNextTick(() => AutoSar.AfterTransfer(job, h));
            }
            Safe(ClearStatus);
            Safe(RestoreHelicopterFlags);
            Safe(Towed.End);
            Safe(ReleaseBingo);
        }

        private void Safe(Action a)
        {
            try { a(); }
            catch (Exception ex) { Log.Warn($"job {Id}: cleanup step failed: {ex.Message}"); }
        }

        internal void LeaveQueues()
        {
            // Not only if this job added it: a helicopter left in the queue at its head would block
            // every landing on the ship (HoldingPattern releases index 0 only). But never when one of
            // the game's own deck jobs has this helicopter (a return to base the player ordered during
            // the transfer): that entry is the game's, and without it HoldingPattern never releases the
            // helicopter (it stayed circling the carrier, F83 report, 23 Nov).
            if (Deck != null && Helo != null && !GameJobHas(Deck, Helo)) Deck._holdingQueue.Remove(Helo);
            _inHoldingQueue = false;
            if (Ship != null && Controller.DecklessQueue.TryGetValue(Ship, out var q)) q.Remove(this);
        }

        /// <summary>Does one of the game's own deck jobs (a return, launch or recovery, not a hover job) have this helicopter?</summary>
        private static bool GameJobHas(FlightDeck fd, ObjectBase helo)
        {
            bool Game(FlightDeckTask t) => t != null && !(t is HoverJob) && t.Vehicle == helo;
            return fd.FlightDeckTasks.Any(Game) || fd._flightDeckTasksToAdd.Any(Game);
        }

        internal void JoinHoldingQueue()
        {
            if (Deck != null && !Deck._holdingQueue.Contains(Helo)) Deck._holdingQueue.Add(Helo);
            _inHoldingQueue = Deck != null;
        }

        /// <summary>
        /// Claims the spot's lift the way a game landing does (HoldingPattern: the landing aircraft
        /// goes into the elevator's _incomingObjects). The game's launch code skips a busy elevator
        /// (HandlePendingLaunchTask), so nothing launches from this pad while the helicopter hovers
        /// over it. Ships whose deck data links the spot to its launch points (BlocksLaunchPoints)
        /// were already safe; the 43 vanilla ships without that link (the Knox, ...) need this.
        /// </summary>
        internal void ClaimElevator(RecoveryPoint rp)
        {
            if (rp?._elevators == null || rp._elevators.Count == 0) return;
            Elevator e = rp._elevators.FirstOrDefault(x => x != null && !x.IsBusy) ?? rp._elevators[0];
            if (e == null) return;
            if (!e._incomingObjects.Contains(Helo)) e._incomingObjects.Add(Helo);
            e._serviceState = FlightDeckPoint.ServiceState.Recovering;
            _elevator = e;
        }

        internal Elevator _elevator;

        private double _tickedAt = -1.0;

        /// <summary>This job has the ship's place for the game's own HIFR (KeepGameHifrAway).</summary>
        internal bool HoldsHifr;

        /// <summary>
        /// A job that isn't on a flight deck's list (a ship with only a hover spot, a fast rope) can't be seen by the
        /// game's own HIFR, which would send a second helicopter in beside it. The game lets one helicopter at a time
        /// have a ship for HIFR (Vessel.HifrReceiver, HifrOperation.TryClaimDeck) and the others wait, so
        /// the job takes that place until it gives up the spot. On a flight deck, HIFR waits for the job by itself.
        /// </summary>
        internal void KeepGameHifrAway()
        {
            if (Helo is Helicopter h) HoldsHifr = Compat.SetHifrReceiver(Ship, h);
        }

        private void LetGameHifrIn()
        {
            if (!HoldsHifr) return;
            HoldsHifr = false;
            if (Ship == null || !ReferenceEquals(Compat.HifrReceiver(Ship), Helo)) return;
            // Ordered to the game's HIFR on this same ship meanwhile: the place is that order's now, and the game clears it.
            if (Helo != null && !Helo.IsDestroyed && Compat.HasHifrOrder(Helo, Ship)) return;
            Compat.SetHifrReceiver(Ship, null);
        }

        internal void ReleaseSpot()
        {
            Safe(LetGameHifrIn);
            if (_recoveryPoint != null)
            {
                _recoveryPoint._incomingObjects.Remove(Helo);
                _recoveryPoint.CleanUp();
                _recoveryPoint = null;
            }
            if (_elevator != null)
            {
                _elevator._incomingObjects.Remove(Helo);
                _elevator.CleanUp();
                _elevator = null;
            }
            if (Ship != null && Controller.DecklessOccupant.TryGetValue(Ship, out var occ) && occ == this)
            {
                Controller.DecklessOccupant.Remove(Ship);
            }
            if (AirOps && Ship != null) Ship._performingAirOps = false;
            AirOps = false;
            PastHold = false;
        }

        /// <summary>
        /// Ends the carry: the game's flight model takes over at the present speed, the altitude
        /// setting the helicopter had before the job comes back, and raft pickups are allowed again.
        /// </summary>
        internal void Detach()
        {
            Attached = false;
            if (Helo == null) return;
            if (_raftPickupSaved) { Helo.RaftPickUpAllowed.Value = _savedRaftPickup; _raftPickupSaved = false; }
            if (Carry.Active) Carry.Release();
            if (!Helo.IsDestroyed && SavedAltitude > 0f) Helo.DesiredAltitude.Value = SavedAltitude;
        }

        /// <summary>No raft pickups while the helicopter is low over the ship.</summary>
        internal void SuspendRaftPickup()
        {
            if (_raftPickupSaved || Helo == null) return;
            _savedRaftPickup = Helo.RaftPickUpAllowed.Value;
            _raftPickupSaved = true;
            Helo.RaftPickUpAllowed.Value = false;
        }

        /// <summary>Puts back what the job turned off on the helicopter for its duration.</summary>
        internal void RestoreHelicopterFlags()
        {
            if (Helo == null) return;
            Helo._checkForWinchester = SavedWinchesterCheck;
        }

        private void RejoinZone()
        {
            if (Sar.Exists(SarZone) && SarZone.AttachUnit(Helo))
            {
                Diag.Event(this, "rejoined SAR zone " + SarZone._zoneName);
                Safe(ReturnToZone);
                return;
            }
            Diag.Event(this, "SAR zone gone; to station instead");
            if (Ship != null && Eligibility.ShipAlive(Ship)) DefaultStation();
        }

        /// <summary>
        /// After a SAR unload, send the helicopter back into its zone: one waypoint near the zone's center. With no
        /// raft to go for, the game's zone logic gives a helicopter nothing at all, so it was left drifting a few
        /// dozen meters from a moving ship and went through the deck (owner, 21 Nov). If the zone does have a raft
        /// for it, the game replaces this route on its next pass (PatrolZone.ProcessSAR: a helicopter with no target
        /// gets FindBestSARRaft and AssignSARRescueRoute, which starts with RemoveWaypoints, whether or not it has
        /// waypoints; the same on both branches). Must come after AttachUnit, which also removes waypoints.
        /// Each helicopter gets its own spot, 0.15 nm from the center at an angle from its ID, so two idle
        /// helicopters never share one.
        /// </summary>
        private void ReturnToZone()
        {
            if (Helo == null || Helo.IsDestroyed || SarZone == null) return;
            Vector3 center = Utils.longLatToLocalV3(SarZone.CenterPosition, Globals._currentCenterTile);
            float angle = (Mathf.Abs(Helo.GetInstanceID()) % 360) * 137.5f * Mathf.Deg2Rad;   // spread evenly, repeatable
            float radius = 0.15f * HoverGeometry.WorldUnitsPerNm;
            Vector3 spot = center + new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle)) * radius;
            GeoPosition geo = Utils.worldPositionFromUnityToLongLat(spot, Globals._currentCenterTile);
            // At least 200 ft for this leg. A SAR helicopter's own setting is the zone's 40 ft, and at that height it
            // flew back through the ship it had just left (owner, 21 Nov). The game sets its rescue height again when
            // it gives it a raft. SavedAltitude is what the end of the job restores, so it is raised too.
            SavedAltitude = Mathf.Max(SavedAltitude, 0.907142f);
            geo._height = SavedAltitude;
            Helo.setWaypointTask(geo, "SAR", WaypointData.WaypointHeightState.Number);
            Diag.Event(this, $"back to the SAR zone: a waypoint 0.15 nm from its center, at {SavedAltitude * Settings.MetersPerModelUnit * 3.28084f:0} ft");
        }

        /// <summary>Where the helicopter goes after leaving the ship (DESIGN.md §F step 8).</summary>
        private void Departure()
        {
            if (PlayerTookOver()) return;
            if (IsRope)
            {
                // No station on the ship (it may be anybody's): one waypoint a quarter of a mile on ahead, the way it
                // is flying, at the height it had before, and it waits there for orders.
                float tr = OutDeg * Mathf.Deg2Rad;
                Vector3 away = Quaternion.Euler(0f, Ship.transform.eulerAngles.y, 0f) * new Vector3(Mathf.Sin(tr), 0f, Mathf.Cos(tr));
                Vector3 p = Helo.transform.position + away * (0.25f * HoverGeometry.WorldUnitsPerNm);
                GeoPosition geo = Utils.worldPositionFromUnityToLongLat(new Vector3(p.x, 0f, p.z), Globals._currentCenterTile);
                geo._height = Mathf.Max(SavedAltitude, 0.907142f);
                Helo.setWaypointTask(geo, "Transit", WaypointData.WaypointHeightState.Number);
                Diag.Event(this, "fast rope done: a waypoint 0.25 nm on ahead");
                return;
            }
            DefaultStation();
        }

        /// <summary>
        /// Repeats the game's own default launch for a helicopter (Spawn.SetupDefaultLaunch, the
        /// same on both branches): the ship's helicopter rally point first if one is set, at its
        /// altitude; otherwise 200 ft. Then a station that follows the ship, 0.1 nm to one side and
        /// 0.05 nm astern, alternating sides and further out with each helicopter the deck has
        /// launched. The mod reads _launchedHelicoptersCount for the spacing but doesn't add to it,
        /// because its helicopters never land to be counted back down.
        /// </summary>
        internal void DefaultStation()
        {
            FlightDeck fd = Ship._obp?._flightDeck;
            if (fd != null && fd._heliInitialWaypoint != Vector3.zero)
            {
                Helo.SetRelativeWaypointTask(fd._heliInitialWaypoint, Ship, "Transit");
                Helo.DesiredAltitude.Value = fd._heliInitialWaypoint.y;
            }
            else
            {
                Helo.DesiredAltitude.Value = 0.907142f;
            }
            Helo.SetRelativeWaypointTask(StationPoint(), Ship, "Station", reachable: false, setHeight: true);
            Diag.Event(this, fd != null && fd._heliInitialWaypoint != Vector3.zero ? "to rally point, then station" : "to station");
        }

        /// <summary>The default station beside the ship, in its level frame (DefaultStation).</summary>
        private Vector3 StationPoint()
        {
            FlightDeck fd = Ship._obp?._flightDeck;
            int launched = fd != null ? Math.Max(0, fd._launchedHelicoptersCount) : 0;
            Vector3 station = new Vector3(0.1f, 0f, -0.05f) * (HoverGeometry.WorldUnitsPerNm * (launched / 2 + 1));
            station.y = 0.907142f;
            if (launched % 2 == 0) station.x = -station.x;
            return station;
        }

        /// <summary>
        /// Where the helicopter goes once it is clear of the ship, as a direction from where it is now in the ship's
        /// level frame (Cleanup and Departure decide the same things in the same order): the player's new order or the
        /// next waypoint of its route, its SAR zone, home, or the station beside the ship. Null: nowhere yet (a rope
        /// with nothing after it, or off to the hold and back), or too near to have a direction.
        /// </summary>
        private Vector3? NextPoint()
        {
            if (Helo == null || Ship == null) return null;
            Vector3 here = Helo.transform.position;
            Quaternion inv = Quaternion.Inverse(Quaternion.Euler(0f, Ship.transform.eulerAngles.y, 0f));
            Vector3? To(Vector3 world, float nearestM = 150f)
            {
                Vector3 d = inv * (world - here);
                d.y = 0f;
                return d.magnitude * Carry.MetersPerUnit < nearestM ? (Vector3?)null : d;
            }
            if (Helo._userRoot != null)
            {
                foreach (ITaskViewModel vm in Helo._userRoot.TaskViewModels)
                {
                    VisualActionTask t = vm?.Task;
                    if (t == null || t == DisplayTask || !(t is GoToWaypointTask || t is GoToRelativePoint || t is GoToRelativeToStationPoint)) continue;
                    return To(Utils.longLatToLocalV3(t.WaypointPosition, Globals._currentCenterTile));
                }
            }
            if (PlayerTookOver())
            {
                // An order with no waypoint of its own: a return to base goes home; anything else, on ahead.
                ObjectBase home = Helo._homeBase;
                return home != null && home != Ship && home._obp?._flightDeck != null && GameJobHas(home._obp._flightDeck, Helo) ? To(home.transform.position) : null;
            }
            if (SarZone != null && Sar.Exists(SarZone)) return To(Utils.longLatToLocalV3(SarZone.CenterPosition, Globals._currentCenterTile));
            if (IsRope || !(TransferComplete || StepName == "Depart")) return null;
            FlightDeck fd = Ship._obp?._flightDeck;
            Vector3 station = fd != null && fd._heliInitialWaypoint != Vector3.zero ? fd._heliInitialWaypoint : StationPoint();
            return To(Ship.transform.position + Quaternion.Euler(0f, Ship.transform.eulerAngles.y, 0f) * station, 60f);
        }

        // ---- Carried paths (DESIGN.md §F steps 4 and 8) ---------------------------------------

        /// <summary>
        /// The way in for this flight (owner, 15 Dec: "any approach direction"): on a measured spot, the clear line
        /// nearest to where the helicopter is now, with its nose left the way it flew. Called at release.
        /// </summary>
        private void ChooseWayIn(RopeSpot rs)
        {
            if (!IsRope || !rs.Straight) { ApproachBearing = rs.Bearing; return; }   // a hoist: the approach with the stop beside the ship
            Vector3 d = Quaternion.Inverse(Quaternion.Euler(0f, Ship.transform.eulerAngles.y, 0f)) * (Helo.transform.position - Ship.transform.TransformPoint(rs.Spot));
            d.y = 0f;
            // Right over the ship: from behind its own tail.
            double from = d.magnitude * Carry.MetersPerUnit > 50f ? Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg
                : Mathf.DeltaAngle(Ship.transform.eulerAngles.y, Helo.transform.eulerAngles.y) + 180f;
            int b = RopeSpotMath.ChooseIn(rs.TallAt, rs.HoverM, from, Ship.getVelocityInKnots(), out bool clear);
            ApproachBearing = b;
            HoverHeading = (float)AMath.Mod360(b + 180.0);
            Diag.Event(this, $"way in: the helicopter is at {AMath.Mod360(from):0} relative, in from {b}{(clear ? "" : " (none is clear: the lowest)")}");
        }

        /// <summary>The climb from the hover to leave along a relative bearing, m: measured, or from the boxes round the ship's parts.</summary>
        private float ClimbOut(float outDeg) =>
            RopeSpot == null ? 0f
            : RopeSpot.Straight ? (float)RopeSpotMath.ClimbFor(RopeSpot.TallAt, RopeSpot.HoverM, outDeg)
            : RopeSpots.ClimbAhead(Ship, SpotLocal, HoverLocal.y, outDeg, RopeSpots.Reach(Helo));

        /// <summary>
        /// Works out the choreography's standoff and level points for this spot (spec §4): along the
        /// ship's approach bearing and to the helicopter's hoist side, widened for the hull and for the
        /// rotor (ApproachMath Choreography, checked against the simulator's vectors). Called at release.
        /// </summary>
        internal void SetUpChoreography()
        {
            OutDeg = (float)AMath.Mod360(ApproachBearing + 180.0);
            Leaving = false;
            StraightWay = IsRope && RopeSpot != null && RopeSpot.Straight;
            ClimbM = ClimbOut(OutDeg);
            if (StraightWay)
            {
                // The slowdown on the final ends over the spot itself.
                StandoffLocal = LevelLocal = HoverLocal;
                LateralM = LevelBackM = 0;
                Diag.Event(this, $"straight in from {ApproachBearing:0}; {ClimbM:0.0} m to climb to fly straight on");
                return;
            }
            // The standoff side: the helicopter's hoist side, unless the ship fixes it (carriers: always from port).
            double hoist = RopeSpot != null && RopeSpot.Side != 0f ? RopeSpot.Side
                : ShipCaps != null && ShipCaps.ApproachSide != 0f ? ShipCaps.ApproachSide : (HeloCaps?.HoistSide ?? 1.0);
            double rotor = HeloCaps != null && HeloCaps.RotorRadiusM > 0f ? HeloCaps.RotorRadiusM : 8.0;
            double hb = (ShipCaps?.BeamMeters ?? 20f) / 2.0, hl = (ShipCaps?.LengthMeters ?? 120f) / 2.0;
            double unitM = Carry.MetersPerUnit * Ship.transform.lossyScale.x;
            var r = Choreography.Compute(Design, (HoverLocal.x, HoverLocal.y, HoverLocal.z), ApproachBearing, hoist, hb, hl, rotor,
                HelicopterLoading.Settings.MetersPerModelUnit, unitM, HelicopterLoading.Settings.StandoffLateralMeters,
                HelicopterLoading.Settings.StandoffLengths, HelicopterLoading.Settings.HelicopterLengthMeters, HelicopterLoading.Settings.SpotLengthMeters);
            StandoffLocal = new Vector3((float)r.Standoff.x, (float)r.Standoff.y, (float)r.Standoff.z);
            LevelLocal = new Vector3((float)r.Level.x, (float)r.Level.y, (float)r.Level.z);
            LateralM = r.LateralM;
            LevelBackM = r.LevelBackM;
            Diag.Event(this, $"choreography: bearing {ApproachBearing:0}, hoist side {(hoist > 0 ? "starboard" : "port")}, lateral {LateralM:0.0} m, level back {LevelBackM:0.0} m");
        }

        /// <summary>
        /// The carried choreography from the standoff point: pause, forward until level with the
        /// spot, then across onto it (the user's bow-spot choreography, used for every spot).
        /// </summary>
        internal List<Carry.Point> ApproachPath()
        {
            if (StraightWay)
            {
                // Already there: the last meter or so, held from now on.
                return new List<Carry.Point> { new Carry.Point { Name = "spot", Local = HoverLocal, LegKnots = 4f, Accel = 0.6f, Dwell = 0f } };
            }
            if (IsRope)
            {
                // A deck or a HoverSpot, whose line nobody has checked: the same way round as for a hoist, but without
                // stopping on the way (owner, 15 Dec: "fast-roping is supposed to be fast").
                return new List<Carry.Point>
                {
                    new Carry.Point { Name = "level", Local = LevelLocal, LegKnots = 14f, Accel = 1.2f, Dwell = -1f, PassMeters = 3f },
                    new Carry.Point { Name = "spot", Local = HoverLocal, LegKnots = 9f, Accel = 1f, Dwell = 0f },
                };
            }
            var s = HelicopterLoading.Settings.StandoffSpeedKnots;
            return new List<Carry.Point>
            {
                new Carry.Point { Name = "standoff", Local = StandoffLocal, LegKnots = s, Accel = 0.5f, Dwell = HelicopterLoading.Settings.StandoffDwellSeconds },
                new Carry.Point { Name = "level", Local = LevelLocal, LegKnots = HelicopterLoading.Settings.CreepSpeedKnots, Accel = HelicopterLoading.Settings.CloseAccel, Dwell = -1f, PassMeters = 1f },
                new Carry.Point { Name = "spot", Local = HoverLocal, LegKnots = HelicopterLoading.Settings.FinalSpeedKnots, Accel = HelicopterLoading.Settings.CloseAccel, Dwell = 0f },
            };
        }

        /// <summary>
        /// The departure leg (spec §10): back out to the level point, 20 m up, and on along the
        /// final away from the spot at 15 kn relative, so a helicopter sent straight back is already
        /// lined up. Passed through, not stopped at.
        /// After a fast rope it is different (owner, 15 Dec): toward wherever it goes next, whichever way
        /// that is. It turns and climbs at the same time over the spot, where everything within its reach is below it,
        /// as high as that way out needs, and is off as its nose comes round.
        /// </summary>
        internal List<Carry.Point> DeparturePath()
        {
            float tr = (float)((ApproachBearing + 180.0) * Mathf.Deg2Rad);
            Vector3 a = new Vector3(Mathf.Sin(tr), 0f, Mathf.Cos(tr));
            if (IsRope)
            {
                Vector3 here = Carry.CurrentLocal;
                float toM = HelicopterLoading.Settings.MetersPerModelUnit;
                Vector3 rel = Carry.RelativeVelocityKnots;
                bool overSpot = new Vector2(here.x - HoverLocal.x, here.z - HoverLocal.z).magnitude * toM < 6f && new Vector2(rel.x, rel.z).magnitude < 8f;
                // Broken off before it got there, it is moving over the ship: on ahead, along the line it's on.
                float noseNow = HoverHeading, outDeg = (float)AMath.Mod360(ApproachBearing + 180.0);
                if (overSpot)
                {
                    Vector3? next = NextPoint();
                    outDeg = next != null ? (float)AMath.Mod360(Mathf.Atan2(next.Value.x, next.Value.z) * Mathf.Rad2Deg) : (float)AMath.Mod360(HoverHeading);
                }
                OutDeg = outDeg;
                ClimbM = ClimbOut(outDeg);
                Vector3 o = new Vector3(Mathf.Sin(outDeg * Mathf.Deg2Rad), 0f, Mathf.Cos(outDeg * Mathf.Deg2Rad));
                // The nose ends up along its flight over the sea at the leg's speed, not along the ship's frame: on a ship
                // under way the two differ, and the nose must not swing back once it is moving.
                const float legKnots = 45f;
                Vector3 sea = o * legKnots + Vector3.forward * Ship.getVelocityInKnots();
                HoverHeading = Mathf.Atan2(sea.x, sea.z) * Mathf.Rad2Deg;
                Leaving = true;
                float turn = Mathf.Abs(Mathf.DeltaAngle(noseNow, HoverHeading));
                // The climb lasts as long as the turn does, so the two are one movement.
                float turnS = turn > Carry.OffWithinDeg ? (turn - Carry.OffWithinDeg) / Carry.LeaveTurnRate + Carry.LeaveTurnRate / Carry.LeaveTurnAccel : 0f;
                float climb = Mathf.Max(ClimbM, 2.5f * turnS);
                float upMps = turnS > 0f ? Mathf.Clamp(climb / turnS, 2.5f, 8f) : 8f;
                Diag.Event(this, $"leaving toward {outDeg:0} relative: a turn of {turn:0} deg and a climb of {climb:0.0} m together ({ClimbM:0.0} m needed that way)");
                float overY = HoverLocal.y + HoverGeometry.MetersToModel(climb);
                var path = new List<Carry.Point>();
                if (overY - here.y > HoverGeometry.MetersToModel(1f))
                {
                    here.y = overY;
                    path.Add(new Carry.Point { Name = "up and round", Local = here, LegKnots = upMps / 0.5144f, Accel = 2.5f, Dwell = -1f, PassMeters = 1.5f });
                }
                // Clear of the hull on that side, and 95 m past the spot at least, also when it was broken off short of it.
                Vector3 from = StraightWay ? new Vector3(HoverLocal.x, here.y, HoverLocal.z) : here;
                float hb = (ShipCaps?.BeamMeters ?? 20f) / 2f, hl = (ShipCaps?.LengthMeters ?? 120f) / 2f;
                float outM = 0f;
                while (outM < 400f && Mathf.Abs(from.x * toM + o.x * outM) < hb && Mathf.Abs(from.z * toM + o.z * outM) < hl) outM += 5f;
                path.Add(new Carry.Point { Name = "away", Local = from + o * HoverGeometry.MetersToModel(Mathf.Max(95f, outM + 30f)) + Vector3.up * HoverGeometry.MetersToModel(10f),
                    LegKnots = legKnots, Accel = 2f, Dwell = -1f, PassMeters = 5f, WaitForNose = overSpot });
                return path;
            }
            Vector3 up = Vector3.up * HoverGeometry.MetersToModel(20f);
            return new List<Carry.Point>
            {
                new Carry.Point { Name = "back", Local = LevelLocal + up, LegKnots = 15f, Accel = 0.5f, Dwell = -1f, PassMeters = 3f },
                new Carry.Point { Name = "away", Local = LevelLocal + up - a * HoverGeometry.MetersToModel(30f), LegKnots = 15f, Accel = 0.5f, Dwell = -1f, PassMeters = 3f },
            };
        }

        // ---- Winch over the spot and the HIFR side station (DESIGN.md "Hoist line, HIFR hose and deck crew") ----

        /// <summary>
        /// The hover point for a spot: with HoverOffsetFromHoist on and a winch point known (HoistPoint),
        /// the helicopter hovers so its winch is over the spot, both sideways and fore and aft (the CH-46
        /// hoists from its stern ramp, 6 m aft, so it hovers 6 m forward). Otherwise as 0.4.3: the fixed
        /// HoverPortOffsetMeters to the side away from the hoist.
        /// </summary>
        internal Vector3 OffsetHover(Vector3 hover)
        {
            if (Settings.HoverOffsetFromHoist != 0 && (ShipCaps == null || ShipCaps.HoverOffsetFromHoist) && HoistPoint.TryGet(Helo, out Vector3 hp, out string source))
            {
                // The hover point came with the helicopter's whole landing pivot taken off (HoverGeometry.HoverLocal), which
                // puts its wheels over the spot. For the winch over the spot only the pivot's height belongs: the winch
                // point is measured from the helicopter's own origin. The CH-46's pivot is 2.7 m aft of its origin, and
                // its line hung 2.7 m forward of the spot (owner's play of 11 Dec, the line in midair by the minesweeper).
                Vector3 pivot = Helo._obp._landingPivot;
                hover += new Vector3(pivot.x, 0f, pivot.z);
                Vector3 v = HoverGeometry.WinchOffset(hover, HoverHeading, hp, Ship);
                Diag.Event(this, $"hover offset from the winch ({source}): winch {hp.x * HoistPoint.MetersPerUnit:0.00},{hp.y * HoistPoint.MetersPerUnit:0.00},{hp.z * HoistPoint.MetersPerUnit:0.00} m");
                return v;
            }
            return HoverGeometry.PortOffset(hover, HoverHeading, HeloCaps?.HoistSide ?? 1f);
        }

        internal bool WantsSideStation => Req.IsFuel && !FuelStop && Settings.HifrSideStation != 0 && !Interrupted;

        /// <summary>
        /// The side station for this job: abeam the hover point in the spot's frame, on the side that turns
        /// the hoist door to the ship, the fuselage HifrSideGapMeters out from the hull side (the ship's
        /// [General] Beam/Length box), the wheels HifrSideHeightMeters above the water but at least
        /// HifrSideMinAboveDeckMeters above the spot's deck. False with a reason when there's no safe one.
        /// </summary>
        internal bool PlanSideStation(out Vector3 side, out string why)
        {
            side = Vector3.zero;
            why = "";
            if (ShipCaps != null && !ShipCaps.HifrSideStation) { why = "the ship's data has HIFRSideStation=0 (no safe side station)"; return false; }
            if (!HasSpot) { why = "no transfer spot"; return false; }
            // The ship's approach side is its clear side (HoverApproachSide: Port by default on a carrier, whose island is
            // to starboard; unset on other ships). The side station is used only when it falls on that side: a
            // starboard-hoist helicopter holds off the ship's port side, a port-hoist one off its starboard side
            // (owner, 22 Nov: one key for ships with a blocked side, instead of also setting HIFRSideStation).
            if (ShipCaps != null && ShipCaps.ApproachSide != 0f && (HeloCaps?.HoistSide ?? 1f) * ShipCaps.ApproachSide < 0f)
            {
                why = $"the ship's approach side is {(ShipCaps.ApproachSide > 0f ? "port" : "starboard")}, and this helicopter's side station would be on the other side";
                return false;
            }
            float m = Settings.MetersPerModelUnit;
            double hb = (ShipCaps?.BeamMeters ?? 14f) / 2.0 / m, hl = (ShipCaps?.LengthMeters ?? 120f) / 2.0 / m;
            float halfW = Settings.HifrFuselageHalfWidthMeters;
            if (HoistPoint.TryGet(Helo, out Vector3 hp, out _)) halfW = Mathf.Max(halfW, Mathf.Abs(hp.x) * HoistPoint.MetersPerUnit);
            double outU = (Settings.HifrSideGapMeters + halfW) / m;
            if (!TransferMath.SideStation(HoverLocal.x, HoverLocal.z, HoverHeading, HeloCaps?.HoistSide ?? 1f, hb, hl, outU,
                out double sx, out double sz, out why)) return false;
            float wheelsM = Mathf.Max(Settings.HifrSideHeightMeters, SpotLocal.y * m + Settings.HifrSideMinAboveDeckMeters);
            float y = wheelsM / m - Helo._obp._landingPivot.y;
            side = new Vector3((float)sx, y, (float)sz);
            return true;
        }

        internal List<Carry.Point> SideOutPath()
        {
            float k = Settings.HifrSideSpeedKnots;
            Vector3 high = new Vector3(SideLocal.x, Mathf.Max(HoverLocal.y, SideLocal.y), SideLocal.z);
            return new List<Carry.Point>
            {
                new Carry.Point { Name = "side out", Local = high, LegKnots = k, Accel = Settings.CloseAccel, Dwell = -1f, PassMeters = 1f },
                new Carry.Point { Name = "side station", Local = SideLocal, LegKnots = k, Accel = Settings.CloseAccel, Dwell = 0f },
            };
        }

        internal List<Carry.Point> SideBackPath()
        {
            float k = Settings.HifrSideSpeedKnots;
            Vector3 high = new Vector3(SideLocal.x, Mathf.Max(HoverLocal.y, SideLocal.y), SideLocal.z);
            return new List<Carry.Point>
            {
                new Carry.Point { Name = "side up", Local = high, LegKnots = k, Accel = Settings.CloseAccel, Dwell = -1f, PassMeters = 1f },
                new Carry.Point { Name = "spot", Local = HoverLocal, LegKnots = k, Accel = Settings.CloseAccel, Dwell = 0f },
            };
        }

        // ---- Steps -------------------------------------------------------------------------

        /// <summary>
        /// Every step's game-facing methods are wrapped: an exception ends the job cleanly
        /// instead of escaping into FlightDeck.OnFixedUpdate / GameMain, which have no guard.
        /// </summary>
        private abstract class Step : IState
        {
            protected readonly HoverJob J;
            private readonly string _name;
            protected Step(HoverJob j, string name) { J = j; _name = name; }
            public int Priority { get; set; }

            public void onEnter()
            {
                if (J.Done) return;
                J.StepName = _name;
                J.StepStartedAt = GameTime.missionElapsedTime;
                try { Diag.Step(J, _name); Enter(); }
                catch (Exception ex) { J.Fail(_name + ".enter", ex); }
            }

            public void onExit()
            {
                if (J.Done && !(this is FinishState)) return;
                try { Exit(); }
                catch (Exception ex) { J.Fail(_name + ".exit", ex); }
            }

            public void onUpdate() { }

            public void onFixedUpdate()
            {
                if (J.Done) return;
                // Once a physics step: the Runner and the deck can both tick a job in the step in which the game's HIFR lets go of the deck.
                if (J._tickedAt == Time.fixedTimeAsDouble) return;
                J._tickedAt = Time.fixedTimeAsDouble;
                try
                {
                    J.WatchRoute();
                    J.CheckBingo();
                    J.CheckHalt();
                    if ((J.BreakawayWanted && !(this is BreakawayState)) || (J.WaveOffWanted && this is ApproachState)) { Diag.Periodic(J); return; }
                    Tick();
                    Diag.Periodic(J);
                }
                catch (Exception ex) { J.Fail(_name + ".tick", ex); }
            }

            protected virtual void Enter() { }
            protected virtual void Exit() { }
            protected virtual void Tick() { }
        }

        /// <summary>
        /// Fly to the ship like the game's own return-to-base flight (ReturnToBase): the game
        /// flies it at full speed, keeping the current altitude, with a descent to 1,000 ft only
        /// once near. The route line runs to the ship (ShowRouteToShip). Counts as a return, so
        /// the ship isn't in air ops yet (_isRTB; beta 261216 on, CountsAsPerformingAirOps).
        /// </summary>
        private sealed class TransitState : Step
        {
            public bool Finished;
            private float _enterDistance;
            private bool _descended;
            private const float ReturnAltitude = 4.53571f;   // 1,000 ft, as ReturnToBase uses
            public TransitState(HoverJob j) : base(j, "Transit") { }

            protected override void Enter()
            {
                J._isRTB = true;
                Compat.SetCountsAsAirOps(J, false);
                J.ShowRouteToShip();
                // Keep the height it's at now (not just the last commanded one, if it was climbing).
                J.Helo.DesiredAltitude.Value = Mathf.Max(J.Helo.transform.position.y, 0.907142f);
                J.Pilot.ToShip();
                _enterDistance = HoverGeometry.EnterDistance(J.Ship);
                J.SetStatus(Text.Get("StatusApproach"), Text.Get("StatusApproach"));
            }

            protected override void Exit()
            {
                J._isRTB = false;
                Compat.SetCountsAsAirOps(J, true);
            }

            protected override void Tick()
            {
                J.CheckInterrupt(attached: false);
                if (J.Interrupted) return;
                float d = HoverGeometry.HorizontalDistance(J.Helo, J.Ship);
                if (d < _enterDistance)
                {
                    Finished = true;
                    return;
                }
                if (!_descended && d < 3f * _enterDistance && J.Helo.DesiredAltitude.Value > ReturnAltitude)
                {
                    J.Helo.DesiredAltitude.Value = ReturnAltitude;
                    _descended = true;
                    Diag.Event(J, "descending to 1,000 ft");
                }
            }
        }

        /// <summary>
        /// Wait for a free spot, only if there's a wait: like the game's own helicopters, it goes
        /// straight in when the spot is free. Otherwise, flight deck: the game's own queue and
        /// helicopter holding pattern, released by the game's stable-branch rule. No flight deck
        /// (or a deck with no helicopter pattern): the mod's own queue and orbit.
        /// </summary>
        private sealed class HoldState : Step
        {
            public bool Released;
            private List<Vector3> _pattern = new List<Vector3>();
            public HoldState(HoverJob j) : base(j, "Hold") { }

            protected override void Enter()
            {
                Released = false;
                _waitReason = null;
                J.WaveOffWanted = false;
                if (J.Deck != null)
                {
                    J.JoinHoldingQueue();
                    _pattern = J.Deck._helicopterHoldWaypoints.ToList();
                }
                else
                {
                    if (!Controller.DecklessQueue.TryGetValue(J.Ship, out var q))
                    {
                        Controller.DecklessQueue[J.Ship] = q = new List<HoverJob>();
                    }
                    if (!q.Contains(J)) q.Add(J);
                }
                if (_pattern.Count == 0)
                {
                    float r = HoverGeometry.MetersToModel(Settings.DecklessHoldRadiusMeters);
                    float h = HoverGeometry.MetersToModel(150f);
                    _pattern = new List<Vector3>
                    {
                        new Vector3(-r, h, 0f), new Vector3(-r, h, -r), new Vector3(r, h, -r), new Vector3(r, h, 0f),
                    };
                }
                // Straight in if the spot is free now.
                TryRelease(onArrival: true);
                if (Released)
                {
                    Diag.Event(J, "straight in, no wait");
                    return;
                }
                string holding = Singleton<LanguageResourceHandler>.Instance.getText("Windows", "Holding");
                J.SetStatus(holding, holding);
                J.Pilot.Orbit(_pattern, StackOffset());
            }

            private void TryRelease(bool onArrival)
            {
                if (J.Deck != null) TryReleaseDeck(onArrival);
                else TryReleaseDeckless();
            }

            protected override void Exit() { J.LeaveQueues(); }

            private float StackOffset()
            {
                if (J.Deck != null)
                {
                    int ahead = 0;
                    foreach (ObjectBase o in J.Deck._holdingQueue)
                    {
                        if (o == null) continue;
                        if (o == J.Helo) break;
                        if (o is Helicopter) ahead++;
                    }
                    float step = J.Deck._helicopterHoldStackSeparation >= 0f ? J.Deck._helicopterHoldStackSeparation : J.Deck._holdStackSeparation;
                    return ahead * step;
                }
                int idx = Controller.DecklessQueue.TryGetValue(J.Ship, out var q) ? Math.Max(0, q.IndexOf(J)) : 0;
                return idx * HoverGeometry.MetersToModel(Settings.HoldStackMeters);
            }

            protected override void Tick()
            {
                J.CheckInterrupt(attached: false);
                if (J.Interrupted) return;
                if (Released) return;
                TryRelease(onArrival: false);
            }

            private string _waitReason;

            /// <summary>Logs why the helicopter is still waiting, each time the reason changes (test 4: a three-minute hold went unexplained).</summary>
            private void Waiting(string why)
            {
                if (why == _waitReason) return;
                _waitReason = why;
                Diag.Event(J, "holding: " + why);
            }

            private void TryReleaseDeck(bool onArrival)
            {
                FlightDeck fd = J.Deck;
                if (!Compat.AirOpsAllowed(fd)) { Waiting("air ops halted on the ship"); return; }
                if (Controller.GameHifrAt(J.Ship)) { Waiting("another helicopter is on the game's own HIFR"); return; }
                if (!fd._landingWhileLaunching && fd.LaunchInProgress) { Waiting("a launch is under way"); return; }
                // Stable rule while holding: only on the pattern's last leg (no 150 s release).
                bool lastLeg = onArrival || J.Pilot.OrbitIndex >= J.Pilot.OrbitCount - 1;
                if (!FirstInLine(fd)) { Waiting("not first in the deck's queue (" + QueueText(fd) + ")"); return; }
                if (!lastLeg) { Waiting("not on the pattern's last leg"); return; }
                if (!fd._baseObject.OnCourse) { Waiting("the ship isn't steady on its course"); return; }
                // Sea state deliberately not checked (decided 19 Nov).
                RecoveryPoint rp = HoverGeometry.FreePoint(fd, J.Helo);
                if (rp == null) { Waiting("no helicopter spot free (busy, blocked, or within its landing interval)"); return; }
                J._recoveryPoint = rp;
                rp._lastUsageStartTime = GameTime.missionElapsedTime;
                if (!rp._incomingObjects.Contains(J.Helo)) rp._incomingObjects.Add(J.Helo);
                rp._serviceState = FlightDeckPoint.ServiceState.Recovering;
                J.ClaimElevator(rp);
                J.HoverHeading = rp._rotation;
                J.SpotLocal = rp._position;
                J.HasSpot = true;
                J.HoverLocal = J.OffsetHover(HoverGeometry.HoverLocal(rp, J.Helo));
                J.ApproachBearing = J.ShipCaps?.ApproachBearing ?? 180f;
                J.SetUpChoreography();
                Released = true;
                Diag.Event(J, $"released to recovery point (hover {J.HoverLocal})");
            }

            private static string QueueText(FlightDeck fd)
            {
                var names = new List<string>();
                foreach (ObjectBase o in fd._holdingQueue) names.Add(o == null ? "(gone)" : o.getUIDAndName());
                return string.Join(", ", names);
            }

            /// <summary>
            /// First in the deck's queue, not counting game helicopters ahead that can't land in
            /// this sea state: they would hold the head forever, and transfers have no sea-state limit.
            /// </summary>
            private bool FirstInLine(FlightDeck fd)
            {
                foreach (ObjectBase o in fd._holdingQueue)
                {
                    if (o == null) continue;
                    if (o == J.Helo) return true;
                    bool ourJob = Controller.JobFor(o) != null;
                    if (!ourJob && o is Helicopter && !fd.CanRecoverHelicopterInCurrentSeaState(o)) continue;
                    return false;
                }
                return false;
            }

            private void TryReleaseDeckless()
            {
                if (!Controller.DecklessQueue.TryGetValue(J.Ship, out var q) || q.IndexOf(J) != 0) { Waiting("not first in the hover spot's queue"); return; }
                if (Controller.DecklessOccupant.ContainsKey(J.Ship)) { Waiting("the hover spot is in use"); return; }
                if (Controller.GameHifrAt(J.Ship)) { Waiting("another helicopter is on the game's own HIFR"); return; }
                if (!J.IsRope && J.Ship._obp?._flightDeck != null)
                {
                    // A deck for airplanes only: not while it is halted, launching or landing them.
                    if (J.Halted) { Waiting("air ops halted on the ship"); return; }
                    if (J.Ship._performingAirOps) { Waiting("the ship is handling its own aircraft"); return; }
                }
                if (!J.Ship.OnCourse) { Waiting("the ship isn't steady on its course"); return; }
                Controller.DecklessOccupant[J.Ship] = J;
                J.KeepGameHifrAway();
                if (J.IsRope)
                {
                    // The rope spot, from the rope's height; the ship is NOT put into air ops and can still be ordered about.
                    RopeSpot rs = J.RopeSpot;
                    // The deck that is under the spot on this ship now (cargo, or a spot height that was a little off).
                    Vector3 spot = rs.Spot;
                    float deck = RopeSpots.SurfaceAt(J.Ship, spot);
                    if (!float.IsNaN(deck)) spot.y = deck;
                    J.HoverHeading = rs.Heading;
                    J.ChooseWayIn(rs);   // and, on a measured spot, the nose the way it flies in
                    J.SpotLocal = spot;
                    J.HasSpot = true;
                    J.HoverLocal = J.OffsetHover(HoverGeometry.HoverLocal(rs, J.Helo) + Vector3.up * (spot.y - rs.Spot.y));
                    J.SetUpChoreography();
                    J.SnapshotShipRoute();
                    Released = true;
                    Diag.Event(J, $"released to the rope spot ({rs.Source}; hover {J.HoverLocal}, {rs.HoverM:0.0} m over the deck, deck {spot.y * Settings.MetersPerModelUnit:0.0} m)");
                    return;
                }
                J.HoverHeading = J.ShipCaps.HoverHeading;
                J.SpotLocal = J.ShipCaps.HoverSpot;
                J.HasSpot = true;
                Vector3 hover = HoverGeometry.HoverLocal(J.ShipCaps, J.Helo);
                J.ApproachBearing = J.ShipCaps?.ApproachBearing ?? 180f;
                if (J.ShipCaps.Auto)
                {
                    // A spot the mod picked: the height and the way in that suit this helicopter, over the deck as it is now.
                    RopeSpot rs = RopeSpots.For(J.Ship, J.Helo);
                    if (rs != null)
                    {
                        Vector3 spot = rs.Spot;
                        float deck = RopeSpots.SurfaceAt(J.Ship, spot);
                        if (!float.IsNaN(deck)) spot.y = deck;
                        J.RopeSpot = rs;
                        J.ChooseWayIn(rs);
                        J.SpotLocal = spot;
                        hover = HoverGeometry.HoverLocal(rs, J.Helo) + Vector3.up * (spot.y - rs.Spot.y);
                    }
                }
                J.HoverLocal = J.OffsetHover(hover);
                J.SetUpChoreography();
                J.AirOps = true;
                Released = true;
                Diag.Event(J, $"released to hover spot (hover {J.HoverLocal})");
            }
        }

        /// <summary>
        /// The approach (DESIGN.md §F step 4; 0.4.0, from the approach simulator). The game flies
        /// the helicopter onto a long straight final behind the ship, or lets the ship go by
        /// (LineUpPilot). The mod carries only the straight slowdown on the final (FinalCarry), then
        /// the choreography from the standoff point: pause, forward, across onto the spot (Carry).
        /// </summary>
        private sealed class ApproachState : Step
        {
            public bool Finished;
            public ApproachState(HoverJob j) : base(j, "Approach") { }

            protected override void Enter()
            {
                Finished = false;   // entered again after a halt's hold (DESIGN.md §K "Air ops halted")
                J.PastHold = true;
                J.Pilot.Stop();
                if (Settings.SuppressTowedSystems != 0)
                {
                    string note = J.Towed.Begin(J.Helo);
                    if (note.Length > 0) Diag.Event(J, note);
                }
                J.Frame = new FinalFrame(J, J.StandoffLocal, J.ApproachBearing);
                J.LinePilot = new LineUpPilot(J, J.Frame);
                J.FinalCarry = new FinalCarry(J, J.Frame);
                J.LinePilotActive = true;
                J.SetStatus(Text.Get("StatusApproach"), Text.Get("StatusApproach"));
                Diag.Event(J, "line-up: the game flies onto the final");
            }

            protected override void Tick()
            {
                J.CheckInterrupt(attached: false);
                if (J.Interrupted) return;
                J.RefreshSpotClaim();
                if (J.IsRope && (J.ShipRouteChanged() || J.ShipTurning()))
                {
                    // The ship has new orders or is turning: off the approach, hold, and in again once it is steady on its new course.
                    Diag.Event(J, "the ship has new waypoint orders or is turning: waving off to hold");
                    J.ReportShipTurned();
                    if (J.CloseIn) { J.CarryFromFinal(); J.BreakawayWanted = true; }   // on over the ship first (Breakaway), then the hold
                    else J.WaveOff();
                    return;
                }
                if (J.LinePilotActive)
                {
                    if (!J.LinePilot.Handover) return;
                    J.LinePilotActive = false;
                    J.SuspendRaftPickup();
                    J.FinalCarry.Begin(J.LinePilot);
                    Diag.Event(J, $"handover ({J.LinePilot.Why}): carried {J.FinalCarry.PathLengthM:0} m at {J.FinalCarry.V0Kn:0} kn relative, {J.FinalCarry.StartDevDeg:0.0} deg off the line");
                    return;
                }
                if (J.FinalCarry.Active)
                {
                    if (!J.FinalCarry.Arrived) return;
                    J.FinalCarry.Active = false;
                    J.Carry.Begin();
                    J.Carry.SetPath(J.ApproachPath());
                    Diag.Event(J, "at the standoff point: choreography");
                    return;
                }
                if (J.Carry.Active && J.Carry.Arrived)
                {
                    J.Attached = true;
                    Finished = true;
                }
            }
        }

        /// <summary>Rig (before) and Disconnect (after): a fixed delay while holding the hover.</summary>
        private sealed class TimedHoverState : Step
        {
            public bool Finished;
            private readonly bool _rigging;
            private double _until;
            public bool SideMoveReady;
            private double _sideAt = double.MaxValue;
            public TimedHoverState(HoverJob j, bool rigging) : base(j, rigging ? "Rig" : "Disconnect") { _rigging = rigging; }

            protected override void Enter()
            {
                Finished = false;
                if (_rigging) { J.FuelStopStarting = false; J.ResumePending = false; }
                float secs = J.Req.IsFuel
                    ? (_rigging ? Settings.RigSecondsFuel : Settings.DisconnectSecondsFuel)
                    : (_rigging ? Settings.RigSecondsPeople : Settings.DisconnectSecondsPeople);
                // Ship lost while attached: let go at once.
                if (!_rigging && J.ShipLost) secs = 0f;
                _until = GameTime.missionElapsedTime + secs;
                J.TimedSeconds = secs;
                SideMoveReady = false;
                _sideAt = double.MaxValue;
                if (_rigging && J.Req.IsFuel)
                {
                    // The line's travel from the winch to the deck, from the hover height (the visuals use the same number).
                    float m = Settings.MetersPerModelUnit;
                    J.RigStartedAt = GameTime.missionElapsedTime;
                    J.RigSeconds = secs;
                    J.RigTravelM = Mathf.Max(1f, (J.HoverLocal.y - J.SpotLocal.y) * m - 1.3f);
                    if (Settings.HifrSideMoveAtHoseFraction < 1f)
                        _sideAt = J.RigStartedAt + TransferMath.RigHoseRisenAt(Settings.HifrSideMoveAtHoseFraction, secs, J.RigTravelM,
                            Settings.HoistLineSpeedMps, Settings.HoistLineAccelEmptyMps2, Settings.HoistLineAccelLoadedMps2);
                }
                if (_rigging) J.SetStatus(Text.Get("StatusRigging"), Text.Get("InfoRigging"));
                else
                {
                    J.SetStatus(Text.Get("StatusDisconnecting"), Text.Get("InfoDisconnecting"));
                    if (!J.FuelStop) J.Report();   // the order log says so now, not when it is clear of the ship (owner, 15 Dec)
                }
            }

            protected override void Tick()
            {
                if (_rigging) J.CheckInterrupt(attached: true);
                else if (!J.ShipLost && !Eligibility.ShipAlive(J.Ship)) { J.ShipLost = true; Finished = true; return; }
                J.RefreshSpotClaim();
                if (GameTime.missionElapsedTime >= _until && !Finished)
                {
                    if (!_rigging && J.FuelStop) J.EndFuelStop();   // the refuel stop's de-rig: resume the transfer if anything's left
                    Finished = true;
                }
                if (GameTime.missionElapsedTime >= _sideAt) SideMoveReady = true;
            }
        }

        private sealed class TransferState : Step
        {
            public bool Finished;
            private double _last;
            private double _personClock;
            private int _shownKg = -1, _shownMoved = -1, _shownTotal = -1;
            public TransferState(HoverJob j) : base(j, "Transfer") { }

            protected override void Enter()
            {
                Finished = false;
                _last = GameTime.missionElapsedTime;
                _personClock = 0;
                J.PersonClock = 0;
                J.PersonSeconds = J.Req.IsFuel ? 0f : SecondsPerPerson;
                J.Moved = 0;
                J.Total = Target();
                if (J.Total <= 0 && !J.Req.IsFuel) { Finished = true; J.TransferComplete = true; }
                if (J.Req.Kind == TransferKind.LoadPassengers) Troops.CopyLossVariable(J.Ship, J.Helo);
                if (J.Req.Kind == TransferKind.LoadPassengers) Riders.NoteDetachment(J.Req.DetachmentId, J.Ship);   // cosmetic: who they look like when lowered
                Progress();
            }

            private int Target()
            {
                switch (J.Req.Kind)
                {
                    case TransferKind.UnloadSurvivors:
                        return Eligibility.Survivors(J.Helo);
                    case TransferKind.UnloadPassengers:
                    {
                        int have = Troops.Aboard(J.Helo, J.Req.DetachmentId);
                        return J.Req.Count > 0 ? Math.Min(J.Req.Count, have) : have;
                    }
                    case TransferKind.LoadPassengers:
                    {
                        int have = Math.Min(Troops.Aboard(J.Ship, J.Req.DetachmentId), Eligibility.FreeSeats(J.Helo));
                        return J.Req.Count > 0 ? Math.Min(J.Req.Count, have) : have;
                    }
                }
                return 0;
            }

            private float SecondsPerPerson =>
                J.Req.Kind == TransferKind.LoadPassengers ? J.HeloCaps.SecondsUp : J.HeloCaps.SecondsDown;

            protected override void Tick()
            {
                J.CheckInterrupt(attached: true);
                J.RefreshSpotClaim();
                if (J.Interrupted || Finished) return;
                double now = GameTime.missionElapsedTime;
                float dt = (float)Math.Max(0.0, now - _last);
                _last = now;

                if (J.Req.IsFuel)
                {
                    float rate = J.ShipCaps != null ? J.ShipCaps.HifrRate : Settings.DefaultHifrRate;
                    float before = Compat.Fuel(J.Helo);
                    Compat.SetFuel(J.Helo, before + rate * dt);
                    J.FuelTaken += Math.Max(0f, Compat.Fuel(J.Helo) - before);
                    if (Compat.Fuel(J.Helo) >= Compat.MaxFuel(J.Helo) - 0.5f) { Finished = true; J.TransferComplete = true; }
                }
                else
                {
                    // Bingo with nobody on the hoist yet: act now; otherwise after the person on it.
                    if (J.BingoAction != 0 && _personClock < 0.25) { ActOnBingo(); return; }
                    _personClock += dt;
                    while (_personClock >= SecondsPerPerson && J.Moved < J.Total)
                    {
                        _personClock -= SecondsPerPerson;
                        if (!MoveOne()) { J.Total = J.Moved; break; }
                        J.Moved++;
                        Diag.Event(J, $"moved {J.Moved}/{J.Total}");
                        if (J.BingoAction != 0) { ActOnBingo(); return; }
                    }
                    if (J.Moved >= J.Total) { Finished = true; J.TransferComplete = true; }
                    J.PersonClock = _personClock;
                    J.PersonSeconds = SecondsPerPerson;
                }
                Progress();
            }

            /// <summary>Bingo during the transfer (DESIGN.md §K): refuel here, then carry on; or leave.</summary>
            private void ActOnBingo()
            {
                if (J.BingoAction == 1) J.StartFuelStop(Math.Max(0, J.Total - J.Moved));
                else { Finished = true; J.TransferComplete = true; }   // unhook and leave; the game's bingo sends it home at cleanup
                _personClock = 0;
            }

            protected override void Exit()
            {
                if (J.Req.Kind == TransferKind.UnloadPassengers) Troops.ClearLossVariableIfEmpty(J.Helo);
            }

            private bool MoveOne()
            {
                switch (J.Req.Kind)
                {
                    case TransferKind.UnloadSurvivors:
                        if (Eligibility.Survivors(J.Helo) <= 0) return false;
                        J.Helo._obp.CurrentTransportedOnBoard.Value -= 1;
                        return true;
                    case TransferKind.UnloadPassengers:
                        return Troops.MoveOne(J.Helo, J.Ship, J.Req.DetachmentId, J.Req.DetachmentName);
                    case TransferKind.LoadPassengers:
                        if (Eligibility.FreeSeats(J.Helo) <= 0) return false;
                        return Troops.MoveOne(J.Ship, J.Helo, J.Req.DetachmentId, J.Req.DetachmentName);
                }
                return false;
            }

            /// <summary>Builds and sets progress text only when a shown number changes.</summary>
            private void Progress()
            {
                if (J.Req.Kind == TransferKind.Refuel)
                {
                    int kg = Mathf.RoundToInt(Compat.Fuel(J.Helo));
                    if (kg == _shownKg) return;
                    _shownKg = kg;
                    J.SetStatus(Text.Format("StatusRefueling", "kg", kg.ToString("N0"),
                        "max", Mathf.RoundToInt(Compat.MaxFuel(J.Helo)).ToString("N0")), Text.Get("InfoRefueling"));
                    return;
                }
                // The person on the hoist now: 1/4 while the first one goes.
                int n = Math.Min(J.Moved + 1, J.Total);
                if (n == _shownMoved && J.Total == _shownTotal) return;
                _shownMoved = n;
                _shownTotal = J.Total;
                string key = J.Req.Kind == TransferKind.LoadPassengers ? "StatusHoistingUp"
                    : J.Req.Kind == TransferKind.UnloadPassengers ? "StatusLoweringDown" : "StatusLoweringSurvivors";
                J.SetStatus(Text.Format(key, J.Helo, "n", n, "total", J.Total), Text.Format("InfoHoisting", J.Helo, "n", n, "total", J.Total));
            }
        }

        /// <summary>
        /// HIFR side station, out (fuel jobs, Settings.HifrSideStation): after the hookup over the spot, one
        /// carried move to the side station abeam the spot, over the water, where the fuel transfer then runs.
        /// With no safe side station it ends at once and the transfer runs over the spot as in 0.4.3.
        /// </summary>
        private sealed class SideOutState : Step
        {
            public bool Finished;
            private double _giveUpAt;
            private bool _skipped;
            public SideOutState(HoverJob j) : base(j, "Side station") { }

            protected override void Enter()
            {
                Finished = false;
                _skipped = false;
                Vector3 side = Vector3.zero;
                string why = "not carried";
                if (!J.Carry.Active || !J.PlanSideStation(out side, out why))
                {
                    Diag.Event(J, "side station skipped: " + why);
                    _skipped = true;      // still wait for the hose to finish coming up
                    return;
                }
                J.SideLocal = side;
                J.SideUsed = true;
                J.Carry.SetPath(J.SideOutPath());
                _giveUpAt = GameTime.missionElapsedTime + 120.0;
                Diag.Event(J, $"to the side station {side} (hover {J.HoverLocal})");
            }

            protected override void Tick()
            {
                if (Finished) return;
                J.CheckInterrupt(attached: true);
                J.RefreshSpotClaim();
                if (J.Interrupted) return;
                // Fuel doesn't flow until the hose is all the way up, even if the helicopter is at the side already.
                bool hoseUp = GameTime.missionElapsedTime >= J.RigEndsAt;
                if (hoseUp && (_skipped || J.Carry.Arrived || GameTime.missionElapsedTime >= _giveUpAt || !J.Carry.Active)) Finished = true;
            }
        }

        /// <summary>HIFR side station, back: over the spot again for the de-rig, so the hose goes down onto the deck.</summary>
        private sealed class SideBackState : Step
        {
            public bool Finished;
            private double _giveUpAt;
            public SideBackState(HoverJob j) : base(j, "Back over the spot") { }

            protected override void Enter()
            {
                Finished = false;
                if (J.ShipLost || !Eligibility.ShipAlive(J.Ship) || !J.Carry.Active)
                {
                    if (!Eligibility.ShipAlive(J.Ship)) J.ShipLost = true;
                    Finished = true;
                    return;
                }
                J.Carry.SetPath(J.SideBackPath());
                _giveUpAt = GameTime.missionElapsedTime + 120.0;
            }

            protected override void Tick()
            {
                if (Finished) return;
                if (!Eligibility.ShipAlive(J.Ship)) { J.ShipLost = true; Finished = true; return; }
                J.RefreshSpotClaim();
                if (J.Carry.Arrived || GameTime.missionElapsedTime >= _giveUpAt || !J.Carry.Active)
                {
                    J.SideUsed = false;
                    Finished = true;
                }
            }
        }

        /// <summary>
        /// Air ops halted over the deck (DESIGN.md §K): everything lets go at once (the hose drops, a person on the
        /// hook drops to the deck, the empty hook reels in on the way) and the helicopter climbs clear, carried, in a
        /// few seconds. Then the hold, or the end of the job if the transfer was already done or the player took over.
        /// </summary>
        private sealed class BreakawayState : Step
        {
            public bool Finished;
            private double _giveUpAt;
            public BreakawayState(HoverJob j) : base(j, "Breakaway") { }

            protected override void Enter()
            {
                Finished = false;
                J.BreakawayWanted = false;
                J.Attached = false;
                J.SideUsed = false;
                if (J.BreakawaySeq > 0) J.SetStatus(Text.Get("StatusDisconnecting"), Text.Get("InfoDisconnecting"));
                if (J.ShipLost || !Eligibility.ShipAlive(J.Ship) || !J.Carry.Active) { Leave(); return; }
                J.Carry.SetPath(J.BreakawayPath());
                _giveUpAt = GameTime.missionElapsedTime + (J.StraightWay ? 40.0 : 20.0);
            }

            protected override void Tick()
            {
                if (Finished) return;
                J.CheckInterrupt(attached: false);
                if ((J.Interrupted && !J.StraightWay) || !Eligibility.ShipAlive(J.Ship) || !J.Carry.Active || J.Carry.Arrived || GameTime.missionElapsedTime >= _giveUpAt) Leave();
            }

            private void Leave()
            {
                if (!J.ShipLost && !Eligibility.ShipAlive(J.Ship)) J.ShipLost = true;
                Diag.Event(J, $"clear of the deck after {GameTime.missionElapsedTime - J.StepStartedAt:0.0} s");
                if (J.Interrupted || J.TransferComplete || J.ShipLost)
                {
                    J.Cleanup(depart: !J.Interrupted);
                }
                else
                {
                    // To the hold: the game flies it from here; the spot is given up until air ops are allowed again.
                    J.Detach();
                    J.ReleaseSpot();
                    J.Towed.End();
                    J.HasSpot = false;
                }
                Finished = true;
            }
        }

        /// <summary>
        /// The fast rope onto the ship (DESIGN.md §N "Roping onto a ship"): the helicopter is held over the rope spot
        /// by the carry, as for a hoist. A moment to settle, the rope goes out, the men go down one at a time, the
        /// rope is let go and the job goes on to the departure. Without a trigger, each man who lands is moved to
        /// the ship (his own side's or an ally's) or simply leaves the helicopter (anybody else's). With a trigger, nobody is
        /// moved here: the trigger takes them all when the last is down (FastRope.AllowDeliver).
        /// Called off (the player's new order to the helicopter, new waypoint orders to the ship, the ship lost, the
        /// trigger gone quiet): the man on the rope finishes, the rope is let go a second later, and it leaves.
        /// </summary>
        private sealed class RopeState : Step
        {
            public bool Finished;
            private double _throwAt;
            private int _moved;
            private bool _calledOff;
            private bool _disconnecting;
            private int _shown = -1;
            public RopeState(HoverJob j) : base(j, "Rope") { }

            protected override void Enter()
            {
                Finished = false;
                J.Attached = true;
                _moved = 0;
                _calledOff = false;
                _disconnecting = false;
                _shown = -1;
                _throwAt = GameTime.missionElapsedTime + 1.0;   // the carry is already holding the spot
                J.Moved = 0;
                J.Total = J.Rope != null ? J.Rope.Total : 0;
                string s = Text.Format("StatusFastRopeApproach", J.Helo);
                J.SetStatus(s, s);
                if (J.Rope == null || J.Rope.Over) Finished = true;
            }

            private void CallOff(string why)
            {
                if (_calledOff) return;
                _calledOff = true;
                J.Rope.CallOff(why);
                J.Abort(why);
            }

            protected override void Tick()
            {
                if (Finished) return;
                RopeJob r = J.Rope;
                double now = GameTime.missionElapsedTime;
                if (!_calledOff && !r.Completed)
                {
                    J.CheckInterrupt(attached: true);
                    if (J.Interrupted)
                    {
                        _calledOff = true;
                        if (!J.ShipLost && r.Trigger != null) FastRope.Decline(r.Trigger, J.Helo);   // the player's order: not caught again until it has left the circle
                        r.CallOff(J.ShipLost ? "the ship was lost" : "a new order to the helicopter");
                    }
                    else if (J.ShipRouteChanged()) { J.ShipBrokeOff = true; CallOff("the ship has new waypoint orders"); }
                    else if (J.ShipTurning()) { J.ShipBrokeOff = true; CallOff("the ship is turning"); }
                    else if (r.TriggerQuiet) CallOff("the trigger stopped asking (out of the circle, or the trigger was disabled)");
                }
                if (r.ThrowAt < 0)
                {
                    if (_calledOff || r.Over) { Finished = true; J.Report(); return; }
                    if (now < _throwAt) return;
                    if (r.Trigger == null)
                    {
                        // The player's order (Unload passengers onto another side's ship): the detachment and number chosen in the menu.
                        int aboard = J.Helo.EmbarkedGroundPersonnel;
                        if (!string.IsNullOrEmpty(J.Req.DetachmentId))
                        {
                            GroundCargoManifestEntry e = J.Helo.GroundCargoManifest.FirstOrDefault(x => x != null && x.GroundUnitId == J.Req.DetachmentId);
                            aboard = e != null ? e.Personnel : 0;
                        }
                        r.Total = Math.Max(1, J.Req.Count > 0 ? Math.Min(J.Req.Count, aboard) : aboard);
                        r.MenGoing = r.Total;
                    }
                    J.Total = r.Total;
                    r.DeckLocal = J.SpotLocal;
                    r.ThrowOnto(J.Ship.transform.TransformPoint(J.SpotLocal));
                    return;
                }
                int landed = r.Landed(now);
                if (r.Trigger == null)
                {
                    while (_moved < landed)
                    {
                        bool friendly = Eligibility.Friendly(J.Ship, J.Helo);
                        string det = J.Req.DetachmentId;
                        bool went = friendly
                            ? (string.IsNullOrEmpty(det) ? Troops.MoveAnyOne(J.Helo, J.Ship) : Troops.MoveOne(J.Helo, J.Ship, det, J.Req.DetachmentName))
                            : Troops.DropOne(J.Helo, det);
                        if (!went) { landed = _moved; break; }
                        _moved++;
                        Diag.Event(J, $"down the rope {_moved}/{r.Total}" + (friendly ? "" : " (not a friendly ship: off the helicopter's list only)"));
                    }
                    J.Moved = _moved;
                    if (r.Finished && !r.Completed && !r.Aborting)
                    {
                        Troops.ClearLossVariableIfEmpty(J.Helo);
                        J.TransferComplete = true;
                        r.Complete();
                    }
                }
                else
                {
                    // The trigger takes them all at once when the last man is down; until then nobody has left the helicopter.
                    J.Moved = r.Completed ? r.Total : 0;
                    if (r.Completed) J.TransferComplete = true;
                }
                int n = Mathf.Clamp(landed + 1, 1, Math.Max(1, r.MenGoing));
                if (_calledOff || r.Completed || r.Aborting)
                {
                    // Nobody else is going: the last man is down, or the rope was called off (the man on it finishes).
                    if (!_disconnecting)
                    {
                        _disconnecting = true;
                        J.SetStatus(Text.Get("StatusDisconnecting"), Text.Get("InfoDisconnecting"));
                        J.Report();
                    }
                }
                else if (n != _shown)
                {
                    _shown = n;
                    string s = Text.Format("StatusFastRoping", J.Helo, "n", n, "total", r.Total);
                    J.SetStatus(s, s);
                }
                if (r.Completed || r.Aborting)
                {
                    if (now >= r.LetGoAt) r.RecordLetGoNow();
                    if (now >= r.LeaveAt) { r.EndForOwner(vanish: false); Finished = true; }
                }
            }
        }

        /// <summary>
        /// Leave the ship: a carried move up and away to port, then the game's flight takes over
        /// with the route or default station. Skipped if the player has already given new orders
        /// or the ship is lost.
        /// </summary>
        private sealed class DepartState : Step
        {
            public bool Finished;
            public DepartState(HoverJob j) : base(j, "Depart") { }

            protected override void Enter()
            {
                J.Attached = false;
                J.CarryFromFinal();   // broken off close in on a straight way in
                // From a rope, or over a spot the mod picked itself, it flies clear first and then follows a new order: let go
                // over the deck, it could turn into whatever stands there. A hoist still beside the ship is let go at once.
                if (J.ShipLost || (J.PlayerTookOver() && (J.RopeSpot == null || Beside())) || !J.Carry.Active)
                {
                    Leave();
                    return;
                }
                J.Carry.SetPath(J.DeparturePath());
            }

            private static float Flat(Vector3 v) => new Vector2(v.x, v.z).magnitude;

            /// <summary>A hoist that is out beside the ship, clear of the deck: a new order is followed at once.</summary>
            private bool Beside() =>
                !J.IsRope && J.Carry.Active && Flat(J.Carry.CurrentLocal - J.HoverLocal) > 0.8f * Flat(J.LevelLocal - J.HoverLocal);

            protected override void Tick()
            {
                if (Finished) return;
                if ((J.PlayerTookOver() && (J.RopeSpot == null || Beside())) || !Eligibility.ShipAlive(J.Ship) || !J.Carry.Active || J.Carry.Arrived) Leave();
            }

            private void Leave()
            {
                if (!J.ShipLost && !Eligibility.ShipAlive(J.Ship)) J.ShipLost = true;
                J.Cleanup(depart: true);
                Finished = true;
            }
        }

        private sealed class FinishState : Step
        {
            public FinishState(HoverJob j) : base(j, "Finish") { }

            protected override void Enter()
            {
                if (J.Done) return;
                J.Cleanup(depart: false);
                J.Done = true;
                J._forceRecoveryPhase = ForceRecoveryPhase.Unavailable;
                if (J.Deck != null) J.Deck.removeFlightDeckTask(J, delayed: true);
                Controller.Remove(J);
                J.Report();
            }
        }

        private bool _tookOver;

        /// <summary>True when the interruption came from the player (a new route or order), so nothing should be added to the route.</summary>
        internal bool PlayerTookOver() =>
            _tookOver || (Helo != null && (RouteTakenOver() ||
            (Helo.CurrentOrder.Value != null && Helo.CurrentOrder.Value.OrderType != Order.Type.None)));

        /// <summary>
        /// The ship turned while the helicopter was on the approach to rope onto it: the same message as over the deck
        /// (owner, 15 Dec), each time it waves off. The job goes on (hold, then in again), so Report still has its say at the end.
        /// </summary>
        private void ReportShipTurned()
        {
            if (Helo == null || Helo.IsDestroyed || Ship == null || !Helo.IsPlayerObject) return;
            try { Text.Announce(Helo, Ship, Text.Format("LogRopeShipTurned", "n", 0, "total", Total)); }
            catch (Exception ex) { Log.Warn("order log message failed: " + ex.Message); }
        }

        private bool _reported;

        /// <summary>Order log message when it starts to disconnect, or at the end if it never got that far (DESIGN.md §G, STRINGS.md §4). Once.</summary>
        internal void Report()
        {
            if (Helo == null || Helo.IsDestroyed || Ship == null || !Helo.IsPlayerObject) return;
            if (_reported) return;
            _reported = true;
            int kg = Mathf.RoundToInt(FuelTaken);
            bool complete = !Interrupted;
            Moved += MovedEarlier;
            Total += MovedEarlier;
            MovedEarlier = 0;
            bool ropeStep = IsRope && Rope != null && (Attached || Rope.ThrowAt >= 0);   // broken off over the deck, anybody down or not
            if (Moved == 0 && FuelTaken <= 0f && Interrupted && !ShipLost && !ShipBrokeOff && !ropeStep) return;
            if (IsRope && complete && Moved == 0) return;   // the rope job ended by itself before anybody went down
            string msg;
            string det = Text.ShortName(Req.DetachmentName);
            switch (Req.Kind)
            {
                case TransferKind.Refuel:
                    msg = complete ? Text.Format("LogRefuelDone", "kg", kg.ToString("N0")) : Text.Format("LogRefuelStopped", "kg", kg.ToString("N0"));
                    break;
                case TransferKind.LoadPassengers:
                    msg = complete ? Text.Format("LogLoaded", "n", Moved, "detachment", det) : Text.Format("LogTransferStopped", "n", Moved, "total", Total);
                    break;
                case TransferKind.UnloadPassengers:
                    msg = complete ? Text.Format("LogUnloaded", "n", Moved, "detachment", det) : Text.Format("LogTransferStopped", "n", Moved, "total", Total);
                    break;
                case TransferKind.FastRope:
                    msg = complete ? Text.Format("LogRoped", "n", Moved)
                        : Text.Format(ShipBrokeOff ? "LogRopeShipTurned" : "LogRopeStopped", "n", Rope != null && Rope.Trigger != null ? Rope.MenGoing : Moved, "total", Total);
                    break;
                default:
                    msg = complete ? Text.Format("LogSurvivorsUnloaded", "n", Moved) : Text.Format("LogTransferStopped", "n", Moved, "total", Total);
                    break;
            }
            try { Text.Announce(Helo, Ship, msg); }
            catch (Exception ex) { Log.Warn("order log message failed: " + ex.Message); }
        }
    }
}
