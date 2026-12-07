using System;
using System.Collections.Generic;
using Contracts;

namespace KSPDashboard
{
    using Obj = Dictionary<string, object>;

    /// <summary>Telemetry about the space program as a whole, not one vessel.</summary>
    public static class Program
    {
        public static object Info()
        {
            Game game = HighLogic.CurrentGame;
            var d = new Obj { { "mode", game.Mode.ToString() } };
            if (Funding.Instance != null) d["funds"] = Funding.Instance.Funds;
            if (ResearchAndDevelopment.Instance != null)
                d["science"] = (double)ResearchAndDevelopment.Instance.Science;
            if (Reputation.Instance != null) d["reputation"] = (double)Reputation.Instance.reputation;

            int craft = 0, debris = 0;
            foreach (Vessel v in FlightGlobals.Vessels)
            {
                if (v == null) continue;
                switch (v.vesselType)
                {
                    case VesselType.Debris: debris++; break;
                    case VesselType.Flag:
                    case VesselType.SpaceObject:
                    case VesselType.Unknown:
                        break;
                    default: craft++; break;
                }
            }
            d["vessels"] = craft;
            d["debris"] = debris;
            if (game.CrewRoster != null)
            {
                d["crewAvailable"] = game.CrewRoster.GetAvailableCrewCount();
                d["crewAssigned"] = game.CrewRoster.GetAssignedCrewCount();
            }
            return d;
        }

        /// <summary>The accepted contracts with their objectives, nearest deadline first.</summary>
        public static object ActiveContracts()
        {
            if (ContractSystem.Instance == null) return null;
            var list = new List<Obj>();
            foreach (Contract c in ContractSystem.Instance.Contracts)
            {
                if (c == null || c.ContractState != Contract.State.Active) continue;
                var parameters = new List<object>();
                for (int i = 0; i < c.ParameterCount; i++)
                {
                    ContractParameter p = c.GetParameter(i);
                    if (p == null || string.IsNullOrEmpty(p.Title)) continue;
                    parameters.Add(new Obj
                    {
                        { "title", p.Title },
                        { "state", p.State.ToString() },
                        { "optional", p.Optional },
                    });
                }
                list.Add(new Obj
                {
                    { "id", c.ContractGuid.ToString() },
                    { "title", c.Title },
                    { "agent", c.Agent != null ? c.Agent.Name : "" },
                    { "funds", c.FundsCompletion },
                    { "science", (double)c.ScienceCompletion },
                    { "reputation", (double)c.ReputationCompletion },
                    { "deadline", c.DateDeadline },
                    { "parameters", parameters },
                });
            }
            list.Sort((a, b) => Deadline(a).CompareTo(Deadline(b)));
            return list;
        }

        static double Deadline(Obj c)
        {
            double d = (double)c["deadline"];
            return d > 0 ? d : double.MaxValue;
        }
    }
}
