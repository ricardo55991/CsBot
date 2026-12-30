using System;
using System.Collections.Generic;
using System.Linq;
using CsBotManager;

namespace CsBotManager.PositioningV4.CtFullTeam;

public sealed class PositioningV4CtFullTeamPlanner
{
    public const string CertifiedMapId = "de_mirage";

    // 17 spots CT certificados com P95 <= 18.0s (mid_catwalk_short rejeitado por P95=18.2s > 18.0s)
    public static readonly IReadOnlyDictionary<string, string> CertifiedCtDefensiveSpots =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            // A (7 spots certificados <= 18s)
            ["a_triple_box_hold"] = "A",
            ["a_shadow_under_palace"] = "A",
            ["ct_a_sand_pit_under_palace_hold_caverna"] = "A",
            ["ct_retake_a_ticket_hold_ramp"] = "A",
            ["ct_retake_a_stairs_clear_site"] = "A",
            ["ct_retake_a_jungle_entry_stairs"] = "A",
            ["ct_retake_a_jungle_entry_site"] = "A",
            // Mid (3 spots certificados <= 18s)
            ["mid_connector_top_stairs"] = "Mid",
            ["mid_connector_top_hold_underpass"] = "Mid",
            ["ct_b_short_arch_hold_mid"] = "Mid",
            // B (7 spots certificados <= 18s)
            ["b_short_pillar_hold_apps"] = "B",
            ["b_forest_bench_hold_apps"] = "B",
            ["ct_b_edward_under_apps"] = "B",
            ["ct_b_empty_pillar_jail"] = "B",
            ["ct_retake_b_kitchen_entry"] = "B",
            ["ct_b_site_market_crossfire_1868"] = "B",
            ["ct_retake_b_market_window_site"] = "B",
            ["ct_retake_b_market_window_tapete"] = "B",
        };

    public static CtRoleReleaseStatus GetRoleReleaseStatus(CtRoleType role) => role switch
    {
        CtRoleType.A_ANCHOR or CtRoleType.B_ANCHOR or CtRoleType.MID_CONTROL
            or CtRoleType.WINDOW_CONTROL or CtRoleType.CONNECTOR_ROTATOR
            or CtRoleType.FLEX_ROTATOR or CtRoleType.SUPPORT => CtRoleReleaseStatus.EXECUTION_APPROVED,
        CtRoleType.RETAKE_ENTRY or CtRoleType.DEFUSER => CtRoleReleaseStatus.SHADOW_ONLY,
        CtRoleType.SAVE => CtRoleReleaseStatus.CONTRACT_ONLY,
        _ => CtRoleReleaseStatus.BLOCKED,
    };

    /// <summary>
    /// TAC-06: Avalia compatibilidade entre a tática escolhida pelo IGL CT e o escopo ativo 2A-1M-2B do V4 CT.
    /// Formações não-2-1-2 (Eco Stack A/B, 1-3-1 Mid Dominance, Cheese 4-stack) retornam false e são diferidas
    /// ao TacticalOrderMaterializer + CtDefenseController sem sequestrar os 5 bots para 2-1-2.
    /// </summary>
    public static bool EvaluateIglCtPlanCompatibilityForV4(
        string? selectedTactic,
        string? tacticName,
        string? playId,
        bool isCheesePlay,
        out CtTeamIntent? mappedIntent,
        out string decisionReason)
    {
        string sel = selectedTactic ?? string.Empty;
        string name = tacticName ?? string.Empty;
        string pid = playId ?? string.Empty;

        bool isStackOrGamble = CsBotManager.Domain.HumanCtPositionPolicy.IsStackOrGambleTactic(sel, name, out _);
        bool isMid131 =
            pid.Contains("CT_MID_AGGRESSIVE_DOMINANCE", StringComparison.OrdinalIgnoreCase) ||
            sel.Contains("1-3-1", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("1-3-1", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Domínio Agressivo de Meio", StringComparison.OrdinalIgnoreCase) ||
            sel.Contains("Domínio Agressivo de Meio", StringComparison.OrdinalIgnoreCase);
        bool isCheeseOrExplicitStack =
            isCheesePlay ||
            pid.Contains("CHEESE", StringComparison.OrdinalIgnoreCase) ||
            pid.Contains("ECO_STACK", StringComparison.OrdinalIgnoreCase) ||
            sel.Contains("CHEESE", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("CHEESE", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Stack Tático", StringComparison.OrdinalIgnoreCase) ||
            sel.Contains("Stack Tático", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Eco Stack", StringComparison.OrdinalIgnoreCase) ||
            sel.Contains("Eco Stack", StringComparison.OrdinalIgnoreCase);

        if (isStackOrGamble || isMid131 || isCheeseOrExplicitStack)
        {
            mappedIntent = null;
            string tag = !string.IsNullOrWhiteSpace(pid) && !string.Equals(pid, "CT_STANDARD_212", StringComparison.OrdinalIgnoreCase)
                ? pid
                : (!string.IsNullOrWhiteSpace(sel) && !string.Equals(sel, "CT_STANDARD_212", StringComparison.OrdinalIgnoreCase)
                    ? sel
                    : (!string.IsNullOrWhiteSpace(name) ? name : "NON_2_1_2"));
            decisionReason = $"DEFERRED_TO_IGL_NON_2_1_2_FORMATION:{tag}";
            return false;
        }

        bool isPassiveOrRetake =
            pid.Contains("CT_RETAKE_PASSIVE_SETUP", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Retake", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Passivo", StringComparison.OrdinalIgnoreCase) ||
            sel.Contains("Retake", StringComparison.OrdinalIgnoreCase) ||
            sel.Contains("Passivo", StringComparison.OrdinalIgnoreCase);
        if (isPassiveOrRetake)
        {
            mappedIntent = CtTeamIntent.PASSIVE_DEFAULT;
            decisionReason = "COMPATIBLE_2_1_2_PASSIVE_RETAKE";
            return true;
        }

        bool isHeavy212 =
            pid.Contains("CT_2_1_2_HEAVY_ANCHOR_B", StringComparison.OrdinalIgnoreCase) ||
            pid.Contains("CT_2_1_2_HEAVY_PALACE_RAMP_A", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Anti-Rush B", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Crossfire Pesado", StringComparison.OrdinalIgnoreCase) ||
            sel.Contains("Anti-Rush B", StringComparison.OrdinalIgnoreCase) ||
            sel.Contains("Crossfire Pesado", StringComparison.OrdinalIgnoreCase);
        if (isHeavy212)
        {
            mappedIntent = CtTeamIntent.STANDARD_2A_1MID_2B;
            decisionReason = "COMPATIBLE_2_1_2_HEAVY_OVERLAY";
            return true;
        }

        bool isStandard =
            pid.Contains("CT_STANDARD_2_1_2_BALANCED", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Padrão", StringComparison.OrdinalIgnoreCase) ||
            sel.Contains("Padrão", StringComparison.OrdinalIgnoreCase);
        if (isStandard)
        {
            mappedIntent = CtTeamIntent.STANDARD_2A_1MID_2B;
            decisionReason = "COMPATIBLE_2_1_2_STANDARD";
            return true;
        }

        mappedIntent = null;
        decisionReason = "COMPATIBLE_DEFAULT_FALLBACK";
        return true;
    }

    public PositioningV4CtFullTeamPlan? BuildFreezeTimePlan(
        int roundId,
        string mapId,
        string snapshotHash,
        IReadOnlyList<CtFreezeBotInput> ctBots,
        IReadOnlyList<CtSpotInput> candidateSpots,
        PositioningV4CtFeatureFlags flags,
        int targetParticipants = 5,
        CtTeamIntent? forcedIntent = null,
        NavMeshGraph? nav = null,
        bool enforceCertifiedActiveScope = false,
        string? humanOccupiedSector = null)
    {
        if (!flags.IsCtFullTeamActive) return null;
        if (!string.Equals(mapId, CertifiedMapId, StringComparison.OrdinalIgnoreCase)) return null;
        if (targetParticipants < 2 || targetParticipants > 5) return null;

        var alive = ctBots.Where(b => b.IsAlive).OrderBy(b => b.Slot).ToList();
        if (alive.Count < targetParticipants) return null;
        var selectedBots = alive.Take(targetParticipants).ToList();

        CtTeamIntent intent;
        if (enforceCertifiedActiveScope)
        {
            intent = forcedIntent ?? (roundId % 2 == 0 ? CtTeamIntent.PASSIVE_DEFAULT : CtTeamIntent.STANDARD_2A_1MID_2B);
            if (!flags.PositioningV4CtShadowOnlyEnabled && !PositioningV4CtActiveScope.IsIntentionExecutable(intent))
                return null; // Fail-closed: intenção SHADOW_ONLY nunca executada fisicamente
        }
        else
        {
            intent = forcedIntent ?? SelectDeterministicIntent(roundId);
        }
        if (intent is CtTeamIntent.A_RETAKE or CtTeamIntent.B_RETAKE or CtTeamIntent.SAVE_SETUP)
            return null;

        var (countA, countMid, countB, roleOrder) = ResolveDistributionAndRoles(intent, targetParticipants, humanOccupiedSector);
        if (targetParticipants == 5 && (countA == 5 || countB == 5 || (countA == 0 && countB == 0)))
            return null;

        // Filtrar somente spots dentro do limite congelado de 18.0s (e estritamente CT_CERTIFIED_ACTIVE_SPOT_SET quando escopo ativo)
        var effectiveSpots = enforceCertifiedActiveScope
            ? candidateSpots.Where(s => PositioningV4CtActiveScope.IsSpotActive(s.SpotId)).ToList()
            : candidateSpots;

        var bySector = new Dictionary<string, List<CtSpotInput>>(StringComparer.OrdinalIgnoreCase)
        {
            ["A"] = effectiveSpots.Where(s => s.RouteCertified && s.EstimatedTimeS <= PositioningV4CtRouteNavigator.FrozenMaxRouteDeadlineSeconds && s.CanonicalSector.Equals("A", StringComparison.OrdinalIgnoreCase)).OrderBy(s => s.SpotId, StringComparer.Ordinal).ToList(),
            ["Mid"] = effectiveSpots.Where(s => s.RouteCertified && s.EstimatedTimeS <= PositioningV4CtRouteNavigator.FrozenMaxRouteDeadlineSeconds && s.CanonicalSector.Equals("Mid", StringComparison.OrdinalIgnoreCase)).OrderBy(s => s.SpotId, StringComparer.Ordinal).ToList(),
            ["B"] = effectiveSpots.Where(s => s.RouteCertified && s.EstimatedTimeS <= PositioningV4CtRouteNavigator.FrozenMaxRouteDeadlineSeconds && s.CanonicalSector.Equals("B", StringComparison.OrdinalIgnoreCase)).OrderBy(s => s.SpotId, StringComparer.Ordinal).ToList(),
        };

        if (bySector["A"].Count < countA || bySector["Mid"].Count < countMid || bySector["B"].Count < countB)
            return null;

        var registry = PositioningV4CtEdgeProfileRegistry.GetCachedForMap(PositioningV4CtEdgeProfileRegistry.MirageMapId);
        var sectorAssignments = new List<(string Sector, CtSpotInput Spot, CtCertifiedPhaseRoute Route, CtCertifiedPhaseRoute? AltRoute)>();
        var usedSpots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var complementaryPairLogs = new List<string>();

        bool TryAssignForIntent(int cA, int cMid, int cB)
        {
            sectorAssignments.Clear();
            usedSpots.Clear();
            complementaryPairLogs.Clear();

            bool PickFrom(string sec, int n, int botStartIdx)
            {
                var pool = bySector[sec];
                int offset = Math.Max(0, roundId - 1) % Math.Max(1, pool.Count);

                // P3A: Quando houver exatamente 2 defensores em A ou B e mais de 2 spots certificados elegíveis,
                // seleciona o melhor par complementar via ComplementaryCoverageScorer.
                if (n == 2 && (sec == "A" || sec == "B") && pool.Count >= 2)
                {
                    var certifiedPairs = new List<(CtSpotInput Spot, CtCertifiedPhaseRoute Route, CtCertifiedPhaseRoute? Alt)>();
                    for (int i = 0; i < pool.Count; i++)
                    {
                        var sp = pool[(offset + i) % pool.Count];
                        if (usedSpots.Contains(sp.SpotId)) continue;
                        var refBot = selectedBots[botStartIdx];
                        var cert = PositioningV4CtPhysicalRouteCertifier.Certify(
                            nav, registry,
                            PositioningV4CtEdgeProfileRegistry.MirageMapId,
                            PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256,
                            PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest,
                            (float)refBot.X, (float)refBot.Y, (float)refBot.Z, sp);
                        if (cert.PrimaryRoute == null) continue;
                        certifiedPairs.Add((sp, cert.PrimaryRoute, cert.AlternativeRoute));
                    }

                    if (certifiedPairs.Count >= 2)
                    {
                        var tacticalCandidates = certifiedPairs
                            .Select(cp => new TacticalSpot
                            {
                                Id = cp.Spot.SpotId,
                                Sector = sec == "A" ? "Bombsite A" : "Bombsite B",
                                X = (float)cp.Spot.X,
                                Y = (float)cp.Spot.Y,
                                Z = (float)cp.Spot.Z,
                                Yaw = (float)cp.Spot.WatchYaw
                            })
                            .ToList();
                        var priorities = sec == "A" ? new[] { "Ramp", "Palace" } : new[] { "Apps", "Short" };
                        var ctx = new ComplementaryCoverageContext(sec, priorities);
                        var sel = ComplementaryCoverageScorer.SelectBestComplementaryPair(tacticalCandidates, ctx, hasReliableVisibilityProof: false);
                        if (sel != null)
                        {
                            var chosenA = certifiedPairs.First(x => string.Equals(x.Spot.SpotId, sel.SpotA.Id, StringComparison.OrdinalIgnoreCase));
                            var chosenB = certifiedPairs.First(x => string.Equals(x.Spot.SpotId, sel.SpotB.Id, StringComparison.OrdinalIgnoreCase));
                            var bot0 = selectedBots[botStartIdx];
                            var bot1 = selectedBots[botStartIdx + 1];
                            var certA = PositioningV4CtPhysicalRouteCertifier.Certify(
                                nav, registry,
                                PositioningV4CtEdgeProfileRegistry.MirageMapId,
                                PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256,
                                PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest,
                                (float)bot0.X, (float)bot0.Y, (float)bot0.Z, chosenA.Spot);
                            var certB = PositioningV4CtPhysicalRouteCertifier.Certify(
                                nav, registry,
                                PositioningV4CtEdgeProfileRegistry.MirageMapId,
                                PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256,
                                PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest,
                                (float)bot1.X, (float)bot1.Y, (float)bot1.Z, chosenB.Spot);
                            if (certA.PrimaryRoute != null && certB.PrimaryRoute != null)
                            {
                                usedSpots.Add(chosenA.Spot.SpotId);
                                usedSpots.Add(chosenB.Spot.SpotId);
                                sectorAssignments.Add((sec, chosenA.Spot, certA.PrimaryRoute, certA.AlternativeRoute));
                                sectorAssignments.Add((sec, chosenB.Spot, certB.PrimaryRoute, certB.AlternativeRoute));
                                complementaryPairLogs.Add($"sector={sec} pair={chosenA.Spot.SpotId}+{chosenB.Spot.SpotId} score={sel.Score.TotalScore:F2}");
                                return true;
                            }
                        }
                    }
                }

                int picked = 0;
                for (int i = 0; i < pool.Count && picked < n; i++)
                {
                    var sp = pool[(offset + i) % pool.Count];
                    if (usedSpots.Contains(sp.SpotId)) continue;
                    var bot = selectedBots[botStartIdx + picked];
                    var cert = PositioningV4CtPhysicalRouteCertifier.Certify(
                        nav, registry,
                        PositioningV4CtEdgeProfileRegistry.MirageMapId,
                        PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256,
                        PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest,
                        (float)bot.X, (float)bot.Y, (float)bot.Z, sp);
                    if (cert.PrimaryRoute == null) continue; // Rejeitado fail-closed (> 18s, aresta proibida ou movimento especial)
                    usedSpots.Add(sp.SpotId);
                    sectorAssignments.Add((sec, sp, cert.PrimaryRoute, cert.AlternativeRoute));
                    picked++;
                }
                return picked == n;
            }

            if (enforceCertifiedActiveScope && targetParticipants == 5 && cA == 2 && cMid == 1 && cB == 2)
            {
                // P3A: Seleciona os 2 spots de A e os 2 spots de B via ComplementaryCoverageScorer (fallback ao pool original se não certificar rota <= 18s),
                // mantendo alocação bot->spot por proximidade física para eliminar body-block no funil do CT Spawn.
                List<CtSpotInput> PickComplementarySectorSpots(string sec, List<CtSpotInput> pool)
                {
                    if (pool.Count >= 2)
                    {
                        var tacticalCandidates = pool
                            .Select(sp => new TacticalSpot
                            {
                                Id = sp.SpotId,
                                Sector = sec == "A" ? "Bombsite A" : "Bombsite B",
                                X = (float)sp.X,
                                Y = (float)sp.Y,
                                Z = (float)sp.Z,
                                Yaw = (float)sp.WatchYaw
                            })
                            .ToList();
                        var priorities = sec == "A" ? new[] { "Ramp", "Palace" } : new[] { "Apps", "Short" };
                        var sel = ComplementaryCoverageScorer.SelectBestComplementaryPair(
                            tacticalCandidates, new ComplementaryCoverageContext(sec, priorities), hasReliableVisibilityProof: false);
                        if (sel != null)
                        {
                            var spA = pool.FirstOrDefault(p => string.Equals(p.SpotId, sel.SpotA.Id, StringComparison.OrdinalIgnoreCase));
                            var spB = pool.FirstOrDefault(p => string.Equals(p.SpotId, sel.SpotB.Id, StringComparison.OrdinalIgnoreCase));
                            if (spA != null && spB != null && !string.Equals(spA.SpotId, spB.SpotId, StringComparison.OrdinalIgnoreCase))
                            {
                                complementaryPairLogs.Add($"sector={sec} pair={spA.SpotId}+{spB.SpotId} score={sel.Score.TotalScore:F2}");
                                return new List<CtSpotInput> { spA, spB };
                            }
                        }
                    }
                    return pool.Take(2).ToList();
                }

                bool TryMatchFiveOrdered(List<(string Sec, CtSpotInput Sp)> ordered)
                {
                    if (ordered.Count < 5) return false;
                    var rem = new List<CtFreezeBotInput>(selectedBots);
                    var pickedList = new List<(CtFreezeBotInput Bot, string Sec, CtSpotInput Sp, CtCertifiedPhaseRoute Route, CtCertifiedPhaseRoute? Alt)>();
                    var localUsed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                    foreach (var (sec, sp) in ordered.Take(5))
                    {
                        CtFreezeBotInput? bestBot = null;
                        CtPhysicalRouteCertificationResult? bestCert = null;
                        foreach (var cand in rem.OrderBy(b => (b.X - sp.X) * (b.X - sp.X) + (b.Y - sp.Y) * (b.Y - sp.Y)))
                        {
                            var cert = PositioningV4CtPhysicalRouteCertifier.Certify(
                                nav, registry,
                                PositioningV4CtEdgeProfileRegistry.MirageMapId,
                                PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256,
                                PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest,
                                (float)cand.X, (float)cand.Y, (float)cand.Z, sp);
                            if (cert.PrimaryRoute != null)
                            {
                                bestBot = cand;
                                bestCert = cert;
                                break;
                            }
                        }
                        if (bestBot == null || bestCert?.PrimaryRoute == null) return false;
                        rem.Remove(bestBot);
                        localUsed.Add(sp.SpotId);
                        pickedList.Add((bestBot, sec, sp, bestCert.PrimaryRoute, bestCert.AlternativeRoute));
                    }

                    var reordered = pickedList.Where(x => x.Sec == "A")
                        .Concat(pickedList.Where(x => x.Sec == "Mid"))
                        .Concat(pickedList.Where(x => x.Sec == "B"))
                        .ToList();
                    selectedBots.Clear();
                    usedSpots.Clear();
                    foreach (var item in reordered)
                    {
                        selectedBots.Add(item.Bot);
                        usedSpots.Add(item.Sp.SpotId);
                        sectorAssignments.Add((item.Sec, item.Sp, item.Route, item.Alt));
                    }
                    return sectorAssignments.Count == 5;
                }

                var compB = PickComplementarySectorSpots("B", bySector["B"]);
                var compA = PickComplementarySectorSpots("A", bySector["A"]);
                var compOrdered = new List<(string Sec, CtSpotInput Sp)>();
                foreach (var sp in compB.OrderByDescending(s => s.SpotId.Contains("bench") ? 1 : 0)) compOrdered.Add(("B", sp));
                foreach (var sp in bySector["Mid"].Take(1)) compOrdered.Add(("Mid", sp));
                foreach (var sp in compA.OrderByDescending(s => s.SpotId.Contains("triple") ? 1 : 0)) compOrdered.Add(("A", sp));

                if (TryMatchFiveOrdered(compOrdered))
                    return true;

                // Fallback determinístico ao pool original se o par complementar não certificar rota <= 18s
                complementaryPairLogs.Clear();
                sectorAssignments.Clear();
                usedSpots.Clear();
                var fallbackOrdered = new List<(string Sec, CtSpotInput Sp)>();
                foreach (var sp in bySector["B"].OrderByDescending(s => s.SpotId.Contains("bench") ? 1 : 0)) fallbackOrdered.Add(("B", sp));
                foreach (var sp in bySector["Mid"]) fallbackOrdered.Add(("Mid", sp));
                foreach (var sp in bySector["A"].OrderByDescending(s => s.SpotId.Contains("triple") ? 1 : 0)) fallbackOrdered.Add(("A", sp));
                return TryMatchFiveOrdered(fallbackOrdered);
            }

            return PickFrom("A", cA, 0) && PickFrom("Mid", cMid, cA) && PickFrom("B", cB, cA + cMid);
        }

        if (!TryAssignForIntent(countA, countMid, countB))
        {
            // Se a intenção rotativa (ex.: B_HEAVY exigindo 3 spots B) não tiver 3 rotas fisicamente certificadas <= 18s
            // após exclusão da janela de Market, cai deterministicamente para STANDARD_2A_1MID_2B (se forcedIntent == null)
            if (forcedIntent == null && intent != CtTeamIntent.STANDARD_2A_1MID_2B && targetParticipants == 5)
            {
                intent = CtTeamIntent.STANDARD_2A_1MID_2B;
                (countA, countMid, countB, roleOrder) = ResolveDistributionAndRoles(intent, targetParticipants);
                if (!TryAssignForIntent(countA, countMid, countB))
                    return null;
            }
            else
            {
                return null;
            }
        }

        if (sectorAssignments.Count != targetParticipants || usedSpots.Count != targetParticipants)
            return null;

        var members = new List<PositioningV4CtMemberPlan>(targetParticipants);
        for (int i = 0; i < targetParticipants; i++)
        {
            var bot = selectedBots[i];
            var (sec, sp, route, altRoute) = sectorAssignments[i];
            var role = roleOrder[i];
            if (GetRoleReleaseStatus(role) != CtRoleReleaseStatus.EXECUTION_APPROVED)
                return null;

            var subgroup = ResolveSubgroup(sec, role);
            string corridor = ResolveCorridor(sec, sp.SpotId);
            var watch = new CtWatchIntent(
                SpotId: sp.SpotId,
                Sector: sec,
                ExpectedWatchYaw: sp.WatchYaw,
                WatchArcDegrees: sec == "Mid" ? 55.0 : 65.0,
                ChokeCovered: corridor,
                CrossfireCandidate: (sec == "A" && countA >= 2) || (sec == "B" && countB >= 2),
                FriendlyObstructionClear: true);

            string mHash = CtHashUtil.Sha256Hex($"{roundId}|{bot.Slot}|{role}|{sp.SpotId}|{route.CtPhaseRouteHash}|{snapshotHash}");
            members.Add(new PositioningV4CtMemberPlan(
                Slot: bot.Slot,
                Role: role,
                Subgroup: subgroup,
                TargetSpotId: sp.SpotId,
                TargetSector: sec,
                TargetX: sp.X,
                TargetY: sp.Y,
                TargetZ: sp.Z,
                CorridorId: corridor,
                WatchIntent: watch,
                EstimatedArrivalS: route.EstimatedP95Seconds,
                MemberPlanHash: mHash,
                CertifiedRoute: route,
                AlternativeRoute: altRoute));
        }

        var subgroups = members
            .GroupBy(m => m.Subgroup)
            .OrderBy(g => g.Key)
            .Select(g =>
            {
                var slots = g.Select(x => x.Slot).OrderBy(s => s).ToList();
                string sgHash = CtHashUtil.Sha256Hex($"{g.Key}|{string.Join(",", slots)}");
                return new PositioningV4CtSubgroupPlan(g.Key, slots, slots[0], g.First().CorridorId, sgHash);
            })
            .ToList();

        string distHash = CtHashUtil.Sha256Hex($"A:{countA}|Mid:{countMid}|B:{countB}");
        string roleHash = CtHashUtil.Sha256Hex(string.Join("|", members.Select(m => $"{m.Slot}:{m.Role}")));
        string watchHash = CtHashUtil.Sha256Hex(string.Join("|", members.Select(m => $"{m.Slot}:{m.WatchIntent.SpotId}:{m.WatchIntent.ExpectedWatchYaw:F1}")));
        string planHash = CtHashUtil.Sha256Hex($"{roundId}|{mapId}|{intent}|{distHash}|{roleHash}|{watchHash}|{snapshotHash}");
        string planId = $"v4_ct_r{roundId}_{intent}_n{targetParticipants}_{string.Join("_", members.Select(m => m.Slot))}";

        return new PositioningV4CtFullTeamPlan(
            CtTeamPlanId: planId,
            RoundId: roundId,
            MapId: mapId,
            Intent: intent,
            CountA: countA,
            CountMid: countMid,
            CountB: countB,
            Members: members,
            Subgroups: subgroups,
            SnapshotHash: snapshotHash,
            CtTeamPlanHash: planHash,
            CtDistributionHash: distHash,
            CtRoleAssignmentHash: roleHash,
            WatchIntentHash: watchHash,
            IsShadowOnly: flags.PositioningV4CtShadowOnlyEnabled,
            ComplementaryPairLogs: complementaryPairLogs.Count > 0 ? complementaryPairLogs.ToArray() : null);
    }

    public static CtTeamIntent SelectDeterministicIntent(int roundId)
    {
        CtTeamIntent[] cycle =
        {
            CtTeamIntent.STANDARD_2A_1MID_2B,
            CtTeamIntent.A_HEAVY,
            CtTeamIntent.B_HEAVY,
            CtTeamIntent.MID_HEAVY,
            CtTeamIntent.PASSIVE_DEFAULT,
            CtTeamIntent.AGGRESSIVE_MID_CONTROL,
        };
        return cycle[Math.Abs(roundId - 1) % cycle.Length];
    }

    public static (int A, int Mid, int B, CtRoleType[] Roles) ResolveDistributionAndRoles(
        CtTeamIntent intent,
        int n,
        string? humanOccupiedSector = null)
    {
        var (baseA, baseMid, baseB) = intent switch
        {
            CtTeamIntent.A_HEAVY or CtTeamIntent.A_ROTATION => (3, 1, 1),
            CtTeamIntent.B_HEAVY or CtTeamIntent.B_ROTATION => (1, 1, 3),
            CtTeamIntent.MID_HEAVY or CtTeamIntent.AGGRESSIVE_MID_CONTROL => (1, 2, 2),
            CtTeamIntent.PASSIVE_DEFAULT => (2, 1, 2),
            _ => (2, 1, 2),
        };

        string normHuman = (humanOccupiedSector ?? string.Empty).Trim();
        bool humanInA = normHuman.Equals("A", StringComparison.OrdinalIgnoreCase);
        bool humanInMid = normHuman.Equals("Mid", StringComparison.OrdinalIgnoreCase);
        bool humanInB = normHuman.Equals("B", StringComparison.OrdinalIgnoreCase);

        static CtRoleType[] BuildRoles(CtTeamIntent it, int a, int m, int b)
        {
            var roles = new List<CtRoleType>(a + m + b);
            for (int i = 0; i < a; i++)
            {
                roles.Add(i == 0
                    ? CtRoleType.A_ANCHOR
                    : (i == 1
                        ? (it == CtTeamIntent.PASSIVE_DEFAULT ? CtRoleType.SUPPORT : CtRoleType.CONNECTOR_ROTATOR)
                        : CtRoleType.SUPPORT));
            }
            for (int i = 0; i < m; i++)
            {
                roles.Add(i == 0
                    ? (it == CtTeamIntent.PASSIVE_DEFAULT ? CtRoleType.MID_CONTROL : CtRoleType.WINDOW_CONTROL)
                    : CtRoleType.MID_CONTROL);
            }
            for (int i = 0; i < b; i++)
            {
                roles.Add(i == 0
                    ? CtRoleType.B_ANCHOR
                    : (i == 1 ? CtRoleType.FLEX_ROTATOR : CtRoleType.SUPPORT));
            }
            return roles.ToArray();
        }

        if (n >= 5)
        {
            return (baseA, baseMid, baseB, BuildRoles(intent, baseA, baseMid, baseB));
        }

        int a = baseA, m = baseMid, b = baseB;

        if (n == 4)
        {
            if (humanInA && a > 0) a--;
            else if (humanInMid && m > 0) m--;
            else if (humanInB && b > 0) b--;
            else
            {
                // Sem humano (ou setor humano já zerado): desconta do setor de maior folga preservando A>=1 e B>=1
                if (b >= a && b > 1) b--;
                else if (a > 1) a--;
                else if (m > 0) m--;
                else if (b > 0) b--;
            }
            return (a, m, b, BuildRoles(intent, a, m, b));
        }

        if (n == 3)
        {
            if (humanInMid)
            {
                int ta = intent is CtTeamIntent.A_HEAVY or CtTeamIntent.A_ROTATION ? 2 : 1;
                int tb = 3 - ta;
                return (ta, 0, tb, BuildRoles(intent, ta, 0, tb));
            }
            if (humanInA)
            {
                if (intent is CtTeamIntent.B_HEAVY or CtTeamIntent.B_ROTATION)
                    return (0, 1, 2, BuildRoles(intent, 0, 1, 2));
                return (1, 1, 1, BuildRoles(intent, 1, 1, 1));
            }
            if (humanInB)
            {
                if (intent is CtTeamIntent.A_HEAVY or CtTeamIntent.A_ROTATION)
                    return (2, 1, 0, BuildRoles(intent, 2, 1, 0));
                return (1, 1, 1, BuildRoles(intent, 1, 1, 1));
            }
            return (1, 1, 1, BuildRoles(intent, 1, 1, 1));
        }

        if (n == 2)
        {
            if (humanInA) return (0, 1, 1, BuildRoles(intent, 0, 1, 1));
            if (humanInB) return (1, 1, 0, BuildRoles(intent, 1, 1, 0));
            return (1, 0, 1, BuildRoles(intent, 1, 0, 1));
        }

        // n <= 1
        if (humanInA) return (0, 0, 1, BuildRoles(intent, 0, 0, 1));
        return (1, 0, 0, BuildRoles(intent, 1, 0, 0));
    }

    private static CtSubgroupType ResolveSubgroup(string sector, CtRoleType role)
    {
        if (role is CtRoleType.CONNECTOR_ROTATOR or CtRoleType.FLEX_ROTATOR) return CtSubgroupType.ROTATOR;
        return sector switch
        {
            "A" => CtSubgroupType.A_DEFENSE,
            "Mid" => CtSubgroupType.MID_CONTROL,
            _ => CtSubgroupType.B_DEFENSE,
        };
    }

    private static string ResolveCorridor(string sector, string spotId) => sector switch
    {
        "A" => spotId.Contains("jungle", StringComparison.OrdinalIgnoreCase) || spotId.Contains("stairs", StringComparison.OrdinalIgnoreCase)
            ? "CT_SPAWN_TO_JUNGLE_STAIRS" : "CT_SPAWN_TO_A_TICKET",
        "Mid" => "CT_SPAWN_TO_MID_WINDOW",
        _ => spotId.Contains("short", StringComparison.OrdinalIgnoreCase) ? "MARKET_TO_SHORT_B" : "CT_SPAWN_TO_MARKET_B",
    };

    public static CtRotationDecision EvaluateRotation(
        PositioningV4CtFullTeamPlan plan,
        CtInformationSnapshot info,
        bool rotationFlagEnabled)
    {
        if (!rotationFlagEnabled)
            return new CtRotationDecision(false, plan.Intent, Array.Empty<int>(), "ROTATION_FLAG_OFF", "NONE");
        if (info.IsStale)
            return new CtRotationDecision(false, plan.Intent, Array.Empty<int>(), "STALE_INFORMATION_REJECTED", "NO_ROTATION_ON_STALE_INFORMATION");
        if (info.SuspectedSite != "A" && info.SuspectedSite != "B")
            return new CtRotationDecision(false, plan.Intent, Array.Empty<int>(), "NO_CONFIRMED_SITE_PRESSURE", "NONE");

        string targetSite = info.SuspectedSite;
        string oppositeSite = targetSite == "A" ? "B" : "A";
        var rotators = plan.Members
            .Where(m => m.TargetSector != targetSite &&
                        (m.Role is CtRoleType.CONNECTOR_ROTATOR or CtRoleType.FLEX_ROTATOR or CtRoleType.MID_CONTROL or CtRoleType.WINDOW_CONTROL))
            .Select(m => m.Slot).Take(2).ToList();

        if (rotators.Count == 0)
            return new CtRotationDecision(false, plan.Intent, Array.Empty<int>(), "NO_ELIGIBLE_ROTATOR", "NO_ROTATOR_STARVATION");
        if (rotators.Count >= plan.Members.Count)
            return new CtRotationDecision(false, plan.Intent, Array.Empty<int>(), "FIVE_CT_ROTATION_BLOCKED", "NO_FIVE_CT_SIMULTANEOUS_ROTATION");

        int remainingOpposite = plan.Members.Count(m => m.TargetSector == oppositeSite && !rotators.Contains(m.Slot));
        if (!info.PlantConfirmed && remainingOpposite < 1)
            return new CtRotationDecision(false, plan.Intent, Array.Empty<int>(), "OPPOSITE_SITE_ANCHOR_REQUIRED", "NO_SIMULTANEOUS_ABANDONMENT_OF_A_AND_B");

        var targetIntent = targetSite == "A" ? CtTeamIntent.A_ROTATION : CtTeamIntent.B_ROTATION;
        return new CtRotationDecision(true, targetIntent, rotators, $"CONFIRMED_PRESSURE_{targetSite}", "NONE");
    }

    public static CtRetakeDefuseShadowProposal? EvaluateRetakeDefuseShadow(
        PositioningV4CtFullTeamPlan plan,
        CtInformationSnapshot info,
        IReadOnlyDictionary<int, bool> kitBySlot,
        double bombTimeRemainingS)
    {
        if (!info.PlantConfirmed) return null;
        if (info.AliveCtCount <= 1 || bombTimeRemainingS < 7.0)
            return new CtRetakeDefuseShadowProposal(CtTeamIntent.SAVE_SETUP, "CONTRACT_ONLY", info.AliveCtCount, null, false, "SAVE_THRESHOLD_SHADOW");
        if (info.AliveCtCount < 2)
            return new CtRetakeDefuseShadowProposal(CtTeamIntent.SAVE_SETUP, "CONTRACT_ONLY", info.AliveCtCount, null, false, "NO_RETAKE_WITHOUT_QUORUM");
        int? defuser = plan.Members.Select(m => m.Slot).FirstOrDefault(s => kitBySlot.GetValueOrDefault(s, false));
        if (defuser == 0 && !kitBySlot.ContainsKey(0)) defuser = plan.Members[0].Slot;
        var intent = info.SuspectedSite == "B" ? CtTeamIntent.B_RETAKE : CtTeamIntent.A_RETAKE;
        return new CtRetakeDefuseShadowProposal(intent, "SHADOW_ONLY", info.AliveCtCount, defuser, kitBySlot.GetValueOrDefault(defuser.Value, false), "RETAKE_DEFUSE_SHADOW_LOGGED");
    }
}

public sealed class PositioningV4CtFullTeamExecutionCoordinator
{
    public PositioningV4CtFeatureFlags Flags { get; }
    public PositioningV4CtFullTeamPlanner Planner { get; } = new();
    public PositioningV4CtTelemetryLogger? Telemetry { get; }

    public PositioningV4CtFullTeamPlan? ActivePlan { get; private set; }
    public CtDegradedExecutionIdentity? DegradedIdentity { get; private set; }
    public bool IsDegraded => DegradedIdentity != null;
    public string ExecutionClassification => IsDegraded
        ? "INITIAL_FULL_TEAM_COMMIT_DEGRADED_AFTER_MEMBER_LOSS"
        : (ActivePlan != null && _leasedSlots.Count == 5 ? "ACTIVE_FULL_TEAM_5_OF_5" : "INACTIVE");
    public bool IsActive => ActivePlan != null && !ActivePlan.IsShadowOnly && _leasedSlots.Count > 0;

    public PositioningV4CtEdgeProfileRegistry EdgeRegistry { get; } = PositioningV4CtEdgeProfileRegistry.GetCachedForMap(PositioningV4CtEdgeProfileRegistry.MirageMapId);
    public PositioningV4CtLocalEdgeTraversalController LocalEdgeController { get; } = new();
    public PositioningV4CtSpawnDepartureScheduler DepartureScheduler { get; } = new();
    public PositioningV4CtTeamSpawnEgressController TeamSpawnEgress { get; } = new();
    private readonly Dictionary<int, CtCertifiedPhaseRoute> _activeRouteOverrideBySlot = new();
    private readonly Dictionary<int, (double X, double Y, int NavAreaId, int WaypointIdx, double Speed2D, bool IsBacktracking)> _liveBotStateBySlot = new();

    private readonly HashSet<int> _leasedSlots = new();
    private readonly HashSet<int> _weaponOwnerSlots = new();
    private readonly HashSet<int> _safeTimeOwnerSlots = new();
    private readonly HashSet<string> _activeReservations = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<int> _tombstonedSlots = new();
    private readonly HashSet<int> _combatPreemptedSlots = new();
    private readonly Dictionary<int, CtExecutionPhase> _phaseBySlot = new();
    private readonly Dictionary<int, int> _waypointIndexBySlot = new();
    private readonly Dictionary<int, int> _holdStartTickBySlot = new();
    private readonly Dictionary<int, CtMemberRevalidationState> _revalidationBySlot = new();
    private readonly Dictionary<int, bool> _lastHoldStopBySlot = new();
    private readonly HashSet<int> _handoffApprovedSlots = new();
    private bool _teamHandoffEmitted;
    private bool _rotationExecutedThisPlan;
    private int _planStartTick;

    public int ActiveLeaseCount => _leasedSlots.Count;
    public int ActiveWeaponOwnerCount => _weaponOwnerSlots.Count;
    public int ActiveSafeTimeOwnerCount => _safeTimeOwnerSlots.Count;
    public int ActiveReservationCount => _activeReservations.Count;
    public int TombstonedMemberCount => _tombstonedSlots.Count;
    public int CombatPreemptedCount => _combatPreemptedSlots.Count;
    public IReadOnlyList<int> LastCompletedSlots { get; private set; } = Array.Empty<int>();
    public int SuppressedWeaponWritesCount { get; private set; }

    public PositioningV4CtFullTeamExecutionCoordinator(PositioningV4CtFeatureFlags flags, string? logDir = null, string? sessionId = null)
    {
        Flags = flags;
        if (!string.IsNullOrWhiteSpace(logDir))
            Telemetry = new PositioningV4CtTelemetryLogger(logDir, sessionId);
    }

    public bool IsSlotControlledByCtV4(int slot) => IsActive && _leasedSlots.Contains(slot) && !_tombstonedSlots.Contains(slot);

    public bool IsWeaponAuthorityActiveForSlot(int slot) =>
        IsActive && _weaponOwnerSlots.Contains(slot) && !_tombstonedSlots.Contains(slot);

    /// <summary>
    /// Consulta pura (AUTH-03): não incrementa SuppressedWeaponWritesCount.
    /// </summary>
    public bool CanExternalWriterModifyWeapon(int botSlot, bool isCombatEmergency) =>
        !IsWeaponAuthorityActiveForSlot(botSlot) || isCombatEmergency;

    public bool TryAuthorizeExternalWeaponWriter(int botSlot, string writerId, bool isCombatEmergency, int tick)
    {
        if (!IsWeaponAuthorityActiveForSlot(botSlot))
            return true;
        if (isCombatEmergency)
            return true;
        SuppressedWeaponWritesCount++;
        if (Telemetry != null)
            Telemetry.SuppressedWeaponWritesCount++;
        return false;
    }

    public bool IsSlotHoldingOrAnchored(int slot) =>
        IsSlotControlledByCtV4(slot) &&
        ((_lastHoldStopBySlot.TryGetValue(slot, out bool lastHold) && lastHold) ||
         (_phaseBySlot.TryGetValue(slot, out var phase) &&
          phase >= CtExecutionPhase.DEFENSIVE_HOLD &&
          phase != CtExecutionPhase.ROTATION_TRANSIT &&
          phase != CtExecutionPhase.FINAL_APPROACH_V3 &&
          phase != CtExecutionPhase.PLAN_CANCELLED));

    private CtBotTickCommand RecordAndReturnCommand(CtBotTickCommand cmd)
    {
        if (cmd.V4Controlling)
            _lastHoldStopBySlot[cmd.BotSlot] = cmd.HoldStop;
        else
            _lastHoldStopBySlot.Remove(cmd.BotSlot);
        return cmd;
    }

    public bool IsSlotPendingRevalidation(int slot) =>
        _revalidationBySlot.TryGetValue(slot, out var st) && st.Result == CtRevalidationResult.PENDING_MEMBER_REVALIDATION;

    public bool TryCommitFreezePlan(PositioningV4CtFullTeamPlan plan, int tick, Func<int, bool>? externalOwnerCheck = null)
    {
        if (!Flags.IsCtFullTeamActive) return false;

        if (plan.IsShadowOnly || Flags.PositioningV4CtShadowOnlyEnabled)
        {
            ActivePlan = plan;
            DegradedIdentity = null;
            LastCompletedSlots = Array.Empty<int>();
            _planStartTick = tick;
            DepartureScheduler.BuildSchedule(plan, tick);
            TeamSpawnEgress.InitializeForPlan(plan, tick);
            if (Telemetry != null)
            {
                Telemetry.ShadowPlansLogged++;
                Telemetry.IntentsCommitted[plan.Intent.ToString()] = Telemetry.IntentsCommitted.GetValueOrDefault(plan.Intent.ToString()) + 1;
                Telemetry.RecordEvent("V4_CT_SHADOW_PLAN_LOGGED", plan.RoundId, tick, new
                {
                    plan_id = plan.CtTeamPlanId,
                    plan_hash = plan.CtTeamPlanHash,
                    intent = plan.Intent.ToString(),
                    count_a = plan.CountA,
                    count_mid = plan.CountMid,
                    count_b = plan.CountB,
                    member_count = plan.Members.Count,
                    slots = plan.Members.Select(m => m.Slot).ToArray(),
                    roles = plan.Members.Select(m => m.Role.ToString()).ToArray(),
                    spots = plan.Members.Select(m => m.TargetSpotId).ToArray(),
                    route_hashes = plan.Members.Select(m => m.CertifiedRoute?.CtPhaseRouteHash ?? "NONE").ToArray(),
                    watch_intent_hash = plan.WatchIntentHash,
                    physical_commands_emitted = 0,
                });
                Telemetry.PersistSummary(0, 0, 0, 0);
            }
            return true;
        }

        if (plan.Members.Select(m => m.Slot).Distinct().Count() != plan.Members.Count)
            return false;
        if (plan.Members.Select(m => m.TargetSpotId).Distinct(StringComparer.OrdinalIgnoreCase).Count() != plan.Members.Count)
        {
            if (Telemetry != null) Telemetry.DuplicateDestinationViolations++;
            return false;
        }

        ReleaseAllResources();
        var stagedSlots = new List<int>(plan.Members.Count);
        var stagedRes = new List<string>(plan.Members.Count);
        try
        {
            foreach (var m in plan.Members)
            {
                if (m.CertifiedRoute == null || m.CertifiedRoute.Waypoints.Length == 0)
                {
                    ReleaseAllResources();
                    return false;
                }
                if (externalOwnerCheck != null && !externalOwnerCheck(m.Slot))
                {
                    ReleaseAllResources();
                    Telemetry?.RecordEvent("V4_CT_ATOMIC_COMMIT_ROLLED_BACK", plan.RoundId, tick, new
                    {
                        plan_id = plan.CtTeamPlanId,
                        failed_slot = m.Slot,
                        acquired_before_rollback = stagedSlots.Count,
                        active_leases_after_rollback = _leasedSlots.Count,
                    });
                    return false;
                }
                stagedSlots.Add(m.Slot);
                stagedRes.Add($"CT_SPOT:{m.TargetSpotId}:{m.Slot}");
            }

            foreach (int s in stagedSlots)
            {
                _leasedSlots.Add(s);
                _weaponOwnerSlots.Add(s);
                _safeTimeOwnerSlots.Add(s);
                _phaseBySlot[s] = CtExecutionPhase.OPENING_DEPLOYMENT;
                _waypointIndexBySlot[s] = 0;
            }
            foreach (string r in stagedRes)
                _activeReservations.Add(r);

            ActivePlan = plan;
            DegradedIdentity = null;
            LastCompletedSlots = Array.Empty<int>();
            _planStartTick = tick;
            DepartureScheduler.BuildSchedule(plan, tick);
            TeamSpawnEgress.InitializeForPlan(plan, tick);

            if (Telemetry != null)
            {
                Telemetry.PlansCommitted++;
                Telemetry.IntentsCommitted[plan.Intent.ToString()] = Telemetry.IntentsCommitted.GetValueOrDefault(plan.Intent.ToString()) + 1;
                Telemetry.RecordEvent("V4_CT_PLAN_ATOMIC_COMMITTED", plan.RoundId, tick, new
                {
                    plan_id = plan.CtTeamPlanId,
                    plan_hash = plan.CtTeamPlanHash,
                    intent = plan.Intent.ToString(),
                    count_a = plan.CountA,
                    count_mid = plan.CountMid,
                    count_b = plan.CountB,
                    member_count = plan.Members.Count,
                    slots = plan.Members.Select(m => m.Slot).ToArray(),
                    roles = plan.Members.Select(m => m.Role.ToString()).ToArray(),
                    spots = plan.Members.Select(m => m.TargetSpotId).ToArray(),
                    route_hashes = plan.Members.Select(m => m.CertifiedRoute!.CtPhaseRouteHash).ToArray(),
                    watch_intent_hash = plan.WatchIntentHash,
                });
            }
            return true;
        }
        catch
        {
            ReleaseAllResources();
            return false;
        }
    }

    /// <summary>
    /// TAC-06: Libera apenas os slots autorizados a rotacionar, preservando os âncoras remanescentes
    /// SEM chamar HandleConfirmedMemberLoss, SEM incrementar MemberLosses e SEM gravar DegradedIdentity.
    /// </summary>
    public bool ReleaseSlotsForAuthorizedRotation(
        IReadOnlyList<int> rotatingSlots,
        int tick,
        string targetSite,
        string reason)
    {
        if (!IsActive || ActivePlan == null || rotatingSlots == null || rotatingSlots.Count == 0)
            return false;

        // TAC-06 safety invariant: revalida contra os slots realmente vivos (_leasedSlots), nunca contra plan.Members
        // que podem conter membros já mortos/tombstoned, evitando abandonar o bombsite oposto ou zerar _leasedSlots!
        string oppositeSite = string.Equals(targetSite, "A", StringComparison.OrdinalIgnoreCase) ? "B" : "A";
        var liveToRotate = new List<int>(rotatingSlots.Count);
        for (int i = 0; i < rotatingSlots.Count; i++)
        {
            int s = rotatingSlots[i];
            if (_leasedSlots.Contains(s) && !_tombstonedSlots.Contains(s) && !liveToRotate.Contains(s))
                liveToRotate.Add(s);
        }
        if (liveToRotate.Count == 0)
            return false;

        int liveAfterCount = _leasedSlots.Count - liveToRotate.Count;
        int liveOppositeAfterCount = 0;
        for (int mi = 0; mi < ActivePlan.Members.Count; mi++)
        {
            var m = ActivePlan.Members[mi];
            if (!_leasedSlots.Contains(m.Slot) || _tombstonedSlots.Contains(m.Slot)) continue;
            if (liveToRotate.Contains(m.Slot)) continue;
            if (string.Equals(m.TargetSector, oppositeSite, StringComparison.OrdinalIgnoreCase))
                liveOppositeAfterCount++;
        }
        if (liveAfterCount < 1 || liveOppositeAfterCount < 1)
            return false;

        int roundId = ActivePlan.RoundId;
        string planId = ActivePlan.CtTeamPlanId;
        int releasedCount = 0;
        var releasedList = new List<int>(liveToRotate.Count);

        for (int i = 0; i < liveToRotate.Count; i++)
        {
            int slot = liveToRotate[i];

            _leasedSlots.Remove(slot);
            _weaponOwnerSlots.Remove(slot);
            _safeTimeOwnerSlots.Remove(slot);
            _activeReservations.RemoveWhere(r => r.EndsWith($":{slot}", StringComparison.OrdinalIgnoreCase));
            LocalEdgeController.ResetSlot(slot, "AUTHORIZED_ROTATION");
            DepartureScheduler.OnMemberRemoved(slot);
            TeamSpawnEgress.OnMemberRemoved(slot, tick);
            _activeRouteOverrideBySlot.Remove(slot);
            _liveBotStateBySlot.Remove(slot);
            _phaseBySlot.Remove(slot);
            _waypointIndexBySlot.Remove(slot);
            _holdStartTickBySlot.Remove(slot);
            _revalidationBySlot.Remove(slot);
            _lastHoldStopBySlot.Remove(slot);
            _handoffApprovedSlots.Remove(slot);

            releasedList.Add(slot);
            releasedCount++;
        }

        if (releasedCount == 0)
            return false;

        _rotationExecutedThisPlan = true;
        if (Telemetry != null)
        {
            Telemetry.RotationShadowOrExecuted++;
            Telemetry.RecordEvent("V4_CT_ROTATION_EXECUTED", roundId, tick, new
            {
                plan_id = planId,
                target_site = targetSite,
                rotating_slots = releasedList.ToArray(),
                remaining_active_members = _leasedSlots.Count,
                reason,
            });
        }
        TryEmitTeamHandoffIfReady(
            tick,
            IsDegraded ? ExecutionClassification : "ACTIVE_TEAM_AFTER_AUTHORIZED_ROTATION",
            isFull5: false);
        return true;
    }

    /// <summary>
    /// Gerencia janela curta (4 ticks = 62.5ms) de PENDING_MEMBER_REVALIDATION sem cancelar coletivamente o time.
    /// </summary>
    public CtRevalidationResult ObserveTransientInvalidity(
        int slot, int tick, bool controllerMatch, bool slotMatch, bool pawnMatch)
    {
        if (!_leasedSlots.Contains(slot) || _tombstonedSlots.Contains(slot))
            return CtRevalidationResult.NONE;

        if (!_revalidationBySlot.TryGetValue(slot, out var st))
        {
            st = new CtMemberRevalidationState
            {
                Slot = slot,
                InvalidFirstTick = tick,
                InvalidLastTick = tick,
                InvalidConsecutiveTicks = 1,
                RevalidationDeadlineTick = tick + CtMemberRevalidationState.MaxConsecutiveInvalidTicks - 1,
                Result = CtRevalidationResult.PENDING_MEMBER_REVALIDATION,
                ControllerIdentityMatch = controllerMatch,
                SlotIdentityMatch = slotMatch,
                PawnIdentityMatch = pawnMatch,
            };
            _revalidationBySlot[slot] = st;
        }
        else
        {
            st.InvalidLastTick = tick;
            st.InvalidConsecutiveTicks++;
            st.ControllerIdentityMatch = controllerMatch;
            st.SlotIdentityMatch = slotMatch;
            st.PawnIdentityMatch = pawnMatch;
        }

        if (st.InvalidConsecutiveTicks >= CtMemberRevalidationState.MaxConsecutiveInvalidTicks || tick > st.RevalidationDeadlineTick)
        {
            st.Result = !controllerMatch ? CtRevalidationResult.MEMBER_DISCONNECTED_CONFIRMED : CtRevalidationResult.MEMBER_INVALID_PERSISTENT;
            return st.Result;
        }
        return CtRevalidationResult.PENDING_MEMBER_REVALIDATION;
    }

    public bool TryMarkMemberRevalidated(int slot, int tick)
    {
        if (_revalidationBySlot.TryGetValue(slot, out var st) && st.Result == CtRevalidationResult.PENDING_MEMBER_REVALIDATION)
        {
            st.Result = CtRevalidationResult.MEMBER_REVALIDATED;
            _revalidationBySlot.Remove(slot);
            if (Telemetry != null)
            {
                Telemetry.TransientInvalidRecoveries++;
                Telemetry.RecordEvent("V4_CT_MEMBER_REVALIDATED", ActivePlan?.RoundId ?? 0, tick, new
                {
                    plan_id = ActivePlan?.CtTeamPlanId ?? "",
                    slot,
                    invalid_first_tick = st.InvalidFirstTick,
                    invalid_last_tick = st.InvalidLastTick,
                    invalid_consecutive_ticks = st.InvalidConsecutiveTicks,
                    revalidation_result = "MEMBER_REVALIDATED",
                });
            }
            return true;
        }
        return false;
    }

    /// <summary>
    /// Remoção atômica de membro confirmado perdido + derivação de identidade degradada + avaliação de quorum (Fase C).
    /// </summary>
    public CtDegradedPolicyDecision HandleConfirmedMemberLoss(
        int slot,
        int tick,
        CtMemberLossKind kind,
        bool isBombPlanted = false,
        Func<int, bool>? postCleanupVerifier = null)
    {
        if (ActivePlan == null) return CtDegradedPolicyDecision.CANCEL_FULL_TEAM;
        if (_tombstonedSlots.Contains(slot)) return CtDegradedPolicyDecision.CANCEL_MEMBER_ONLY; // Idempotente

        int roundId = ActivePlan.RoundId;
        string planId = ActivePlan.CtTeamPlanId;
        bool alreadyHandedOff = _handoffApprovedSlots.Contains(slot);

        Telemetry?.RecordEvent("V4_CT_MEMBER_REMOVAL_STARTED", roundId, tick, new { plan_id = planId, slot, loss_kind = kind.ToString(), already_handed_off_to_v3 = alreadyHandedOff });

        // Liberação atômica dos recursos do slot
        _tombstonedSlots.Add(slot);
        _leasedSlots.Remove(slot);
        _weaponOwnerSlots.Remove(slot);
        _safeTimeOwnerSlots.Remove(slot);
        LocalEdgeController.ResetSlot(slot, "MEMBER_REMOVED");
        DepartureScheduler.OnMemberRemoved(slot);
        TeamSpawnEgress.OnMemberRemoved(slot, tick);
        _activeRouteOverrideBySlot.Remove(slot);
        _liveBotStateBySlot.Remove(slot);
        _phaseBySlot.Remove(slot);
        _waypointIndexBySlot.Remove(slot);
        _holdStartTickBySlot.Remove(slot);
        _revalidationBySlot.Remove(slot);
        _lastHoldStopBySlot.Remove(slot);
        _handoffApprovedSlots.Remove(slot);
        _activeReservations.RemoveWhere(r => r.EndsWith($":{slot}", StringComparison.OrdinalIgnoreCase));

        bool postCondOk = !_leasedSlots.Contains(slot)
            && !_weaponOwnerSlots.Contains(slot)
            && !_safeTimeOwnerSlots.Contains(slot)
            && !_activeReservations.Any(r => r.EndsWith($":{slot}", StringComparison.OrdinalIgnoreCase))
            && (postCleanupVerifier == null || postCleanupVerifier(slot));

        if (!postCondOk)
        {
            if (Telemetry != null) Telemetry.CleanupFailures++;
            Telemetry?.RecordEvent("V4_CT_MEMBER_REMOVAL_FAILED", roundId, tick, new { plan_id = planId, slot, loss_kind = kind.ToString() });
            CancelAndRestoreUtilityAi($"MEMBER_REMOVAL_FAILED_{kind}", tick);
            return CtDegradedPolicyDecision.CANCEL_FULL_TEAM;
        }

        if (Telemetry != null) Telemetry.MemberLosses++;

        // Construir identidade degradada derivada (nunca ACTIVE_FULL_TEAM_5_OF_5 após perda!)
        var activeSlots = _leasedSlots.OrderBy(s => s).ToList();
        var lostSlots = _tombstonedSlots.OrderBy(s => s).ToList();
        var survivingMembers = ActivePlan.Members.Where(m => _leasedSlots.Contains(m.Slot)).ToList();
        int covA = survivingMembers.Count(m => m.TargetSector.Equals("A", StringComparison.OrdinalIgnoreCase));
        int covMid = survivingMembers.Count(m => m.TargetSector.Equals("Mid", StringComparison.OrdinalIgnoreCase));
        int covB = survivingMembers.Count(m => m.TargetSector.Equals("B", StringComparison.OrdinalIgnoreCase));

        string activeHash = CtHashUtil.Sha256Hex(string.Join(",", activeSlots));
        string lostHash = CtHashUtil.Sha256Hex(string.Join(",", lostSlots));
        string covHash = CtHashUtil.Sha256Hex($"A:{covA}|Mid:{covMid}|B:{covB}|planted:{isBombPlanted}");
        string degId = $"deg_{ActivePlan.CtTeamPlanId}_a{activeSlots.Count}_t{tick}";

        DegradedIdentity = new CtDegradedExecutionIdentity(
            Classification: "INITIAL_FULL_TEAM_COMMIT_DEGRADED_AFTER_MEMBER_LOSS",
            InitialTeamSize: ActivePlan.Members.Count,
            ActiveTeamSize: activeSlots.Count,
            LostMemberCount: lostSlots.Count,
            CtDegradedExecutionId: degId,
            ParentCtTeamPlanHash: ActivePlan.CtTeamPlanHash,
            ActiveMemberSetHash: activeHash,
            LostMemberSetHash: lostHash,
            CoverageStateHash: covHash,
            DegradationReason: kind.ToString(),
            DegradationTick: tick);

        Telemetry?.RecordEvent("V4_CT_MEMBER_REMOVED", roundId, tick, new
        {
            plan_id = planId,
            parent_plan_hash = ActivePlan.CtTeamPlanHash,
            degraded_execution_id = degId,
            classification = DegradedIdentity.Classification,
            slot,
            loss_kind = kind.ToString(),
            active_team_size = activeSlots.Count,
            lost_member_count = lostSlots.Count,
            coverage_a = covA,
            coverage_mid = covMid,
            coverage_b = covB,
            coverage_state_hash = covHash,
            slot_leases_remaining = 0,
            slot_reservations_remaining = 0,
        });

        // Avaliação composta da Fase C (nunca apenas active >= 3)
        bool hasDualSiteCoverage = isBombPlanted ? (covA + covB >= 1) : (covA >= 1 && covB >= 1);
        bool destinationsUnique = survivingMembers.Select(m => m.TargetSpotId).Distinct(StringComparer.OrdinalIgnoreCase).Count() == survivingMembers.Count;
        bool routesValid = survivingMembers.All(m => m.CertifiedRoute != null);
        bool noBlockedRole = survivingMembers.All(m => PositioningV4CtFullTeamPlanner.GetRoleReleaseStatus(m.Role) == CtRoleReleaseStatus.EXECUTION_APPROVED);

        if (activeSlots.Count >= 3 && hasDualSiteCoverage && destinationsUnique && routesValid && noBlockedRole)
        {
            TryEmitTeamHandoffIfReady(tick, ExecutionClassification, isFull5: false);
            return CtDegradedPolicyDecision.CONTINUE_DEGRADED_DEFENSE;
        }
        if (activeSlots.Count == 0)
        {
            CancelAndRestoreUtilityAi($"ALL_MEMBERS_LOST_{kind}", tick);
            return CtDegradedPolicyDecision.CANCEL_FULL_TEAM;
        }

        // Cobertura defensiva inviável (ex.: site A ou B abandonado sem C4 confirmada, ou < 3 sobreviventes)
        CancelAndRestoreUtilityAi($"DEGRADED_COVERAGE_UNSAFE_{kind}", tick);
        return CtDegradedPolicyDecision.FALLBACK_SURVIVORS_TO_UTILITY;
    }

    /// <summary>
    /// CT-D2: Libera exclusivamente o slot em combate vivo sem marcar como membro morto/tombstoned,
    /// sem inflar MemberLosses e sem cancelar coletivamente os outros CTs do plano.
    /// </summary>
    public bool ReleaseMemberForCombatPreemption(int slot, int tick, string reason)
    {
        if (!IsActive || ActivePlan == null || !_leasedSlots.Contains(slot) || _tombstonedSlots.Contains(slot))
            return false;

        int roundId = ActivePlan.RoundId;
        string planId = ActivePlan.CtTeamPlanId;

        _leasedSlots.Remove(slot);
        _weaponOwnerSlots.Remove(slot);
        _safeTimeOwnerSlots.Remove(slot);
        _activeReservations.RemoveWhere(r => r.EndsWith($":{slot}", StringComparison.OrdinalIgnoreCase));
        LocalEdgeController.ResetSlot(slot, "COMBAT_PREEMPTION");
        DepartureScheduler.OnMemberRemoved(slot);
        TeamSpawnEgress.OnMemberRemoved(slot, tick);
        _activeRouteOverrideBySlot.Remove(slot);
        _liveBotStateBySlot.Remove(slot);
        _phaseBySlot.Remove(slot);
        _waypointIndexBySlot.Remove(slot);
        _holdStartTickBySlot.Remove(slot);
        _revalidationBySlot.Remove(slot);
        _lastHoldStopBySlot.Remove(slot);
        _handoffApprovedSlots.Remove(slot);
        _combatPreemptedSlots.Add(slot);

        Telemetry?.RecordEvent("V4_CT_MEMBER_COMBAT_PREEMPTED", roundId, tick, new
        {
            plan_id = planId,
            slot,
            reason,
            remaining_active_members = _leasedSlots.Count,
            combat_preempted_count = _combatPreemptedSlots.Count,
        });

        if (_leasedSlots.Count == 0)
        {
            CancelAndRestoreUtilityAi(reason, tick);
            return true;
        }

        TryEmitTeamHandoffIfReady(tick, "ACTIVE_TEAM_AFTER_COMBAT_PREEMPTION", isFull5: false);
        return true;
    }

    private void TryEmitTeamHandoffIfReady(int tick, string classification, bool isFull5)
    {
        if (ActivePlan == null || _leasedSlots.Count == 0) return;
        if (_teamHandoffEmitted || _handoffApprovedSlots.Count < _leasedSlots.Count) return;

        _teamHandoffEmitted = true;
        if (Telemetry != null)
        {
            Telemetry.HandoffsV4ToV3Approved++;
            if (isFull5) Telemetry.Full5Of5Handoffs++;
            else Telemetry.DegradedSurvivorHandoffs++;
            Telemetry.RecordEvent("V4_CT_TO_V3_HANDOFF_APPROVED", ActivePlan.RoundId, tick, new
            {
                plan_id = ActivePlan.CtTeamPlanId,
                parent_plan_hash = ActivePlan.CtTeamPlanHash,
                degraded_execution_id = DegradedIdentity?.CtDegradedExecutionId,
                execution_classification = classification,
                is_full_5_of_5 = isFull5,
                members_handed_off = _handoffApprovedSlots.Count,
                active_v4_members = _leasedSlots.Count,
                combat_preempted_count = _combatPreemptedSlots.Count,
                ownership_gap_ticks = 0,
                dual_owner_ticks = 0,
                v4_safetime_owners_remaining = _safeTimeOwnerSlots.Count,
            });
        }
    }

    public CtBotTickCommand EvaluateBotTick(
        int botSlot,
        int tick,
        double x,
        double y,
        double z,
        string activeWeapon,
        bool isAlive,
        bool enemyVisible,
        bool tookDamage,
        bool isBombPlanted,
        int currentNavAreaId = -1,
        double speed2D = 0.0)
    {
        if (!IsActive || ActivePlan == null || !_leasedSlots.Contains(botSlot) || _tombstonedSlots.Contains(botSlot))
            return RecordAndReturnCommand(new CtBotTickCommand(botSlot, false, CtExecutionPhase.UTILITY_RESTORED, false, 0, 0, 0, false, "INACTIVE"));

        PositioningV4CtMemberPlan? member = null;
        for (int mi = 0; mi < ActivePlan.Members.Count; mi++)
        {
            if (ActivePlan.Members[mi].Slot == botSlot)
            {
                member = ActivePlan.Members[mi];
                break;
            }
        }
        if (member?.CertifiedRoute == null)
            return RecordAndReturnCommand(new CtBotTickCommand(botSlot, false, CtExecutionPhase.UTILITY_RESTORED, false, 0, 0, 0, false, "ROUTE_MISSING"));

        // Se estava em PENDING_MEMBER_REVALIDATION e voltou válido/vivo, recupera sem cancelar!
        TryMarkMemberRevalidated(botSlot, tick);

        if (!isAlive)
        {
            HandleConfirmedMemberLoss(botSlot, tick, CtMemberLossKind.MEMBER_DEAD_CONFIRMED, isBombPlanted);
            return RecordAndReturnCommand(new CtBotTickCommand(botSlot, false, CtExecutionPhase.UTILITY_RESTORED, false, 0, 0, 0, false, "MEMBER_DEAD_CONFIRMED"));
        }
        if (enemyVisible || tookDamage)
        {
            string reason = enemyVisible ? "ENEMY_VISIBLE_INTERRUPTION" : "DAMAGE_INTERRUPTION";
            ReleaseMemberForCombatPreemption(botSlot, tick, reason);
            return RecordAndReturnCommand(new CtBotTickCommand(botSlot, false, CtExecutionPhase.UTILITY_RESTORED, false, 0, 0, 0, false, reason));
        }

        // Deadline congelado de 18.0s para deployment até handoff (não aumentado!)
        double elapsedS = Math.Max(0.0, (tick - _planStartTick) / 64.0);
        if (!_handoffApprovedSlots.Contains(botSlot) && elapsedS > PositioningV4CtRouteNavigator.FrozenMaxRouteDeadlineSeconds)
        {
            CancelAndRestoreUtilityAi("CT_GLOBAL_DEADLINE_EXCEEDED", tick);
            return RecordAndReturnCommand(new CtBotTickCommand(botSlot, false, CtExecutionPhase.UTILITY_RESTORED, false, 0, 0, 0, false, "CT_GLOBAL_DEADLINE_EXCEEDED"));
        }

        bool isKnife = PositioningV4WeaponPolicyController.IsKnife(activeWeapon);
        int wpIdx = _waypointIndexBySlot.GetValueOrDefault(botSlot, 0);
        bool isBack = LocalEdgeController.GetSlotState(botSlot) is { } prevSt &&
                      prevSt.MaxSignedDistObserved > 0.0 && (prevSt.MaxSignedDistObserved - prevSt.LastSignedDist) > 18.0;
        _liveBotStateBySlot[botSlot] = (x, y, currentNavAreaId, wpIdx, speed2D, isBack);

        // Stage 2-SCOPE-R1 (Fase C): Egress Global Team-Level (FunnelCapacity = 1 antes da divergência física A/Mid/B)
        if (!TeamSpawnEgress.EvaluateMember(botSlot, tick, x, y, currentNavAreaId, wpIdx, speed2D, _liveBotStateBySlot, out string egressReason))
        {
            return RecordAndReturnCommand(new CtBotTickCommand(
                BotSlot: botSlot,
                V4Controlling: true,
                Phase: CtExecutionPhase.OPENING_DEPLOYMENT,
                HoldStop: true,
                TargetX: (float)x,
                TargetY: (float)y,
                TargetZ: (float)z,
                RequirePrimarySwitch: isKnife,
                Reason: egressReason,
                UseInternalNavSteerFallback: false));
        }

        var activeRoute = _activeRouteOverrideBySlot.GetValueOrDefault(botSlot, member.CertifiedRoute);
        double remainingDeadlineS = Math.Max(0.0, PositioningV4CtRouteNavigator.FrozenMaxRouteDeadlineSeconds - elapsedS);
        var edgeStep = LocalEdgeController.EvaluateStep(
            botSlot, ActivePlan.CtTeamPlanHash, activeRoute, member.AlternativeRoute,
            EdgeRegistry,
            PositioningV4CtEdgeProfileRegistry.MirageMapId,
            PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256,
            PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest,
            tick, x, y, z, currentNavAreaId, speed2D, remainingDeadlineS, ref wpIdx);
        if (edgeStep.TriggeredAlternativeRoute && member.AlternativeRoute != null)
        {
            _activeRouteOverrideBySlot[botSlot] = member.AlternativeRoute;
            activeRoute = member.AlternativeRoute;
            wpIdx = 0;
        }
        if (edgeStep.EdgeFailed)
        {
            SyncR2Telemetry();
            HandleConfirmedMemberLoss(botSlot, tick, CtMemberLossKind.MEMBER_INVALID_PERSISTENT, isBombPlanted);
            return RecordAndReturnCommand(new CtBotTickCommand(botSlot, false, CtExecutionPhase.UTILITY_RESTORED, false, 0, 0, 0, false, edgeStep.Reason, false));
        }
        var nextWp = edgeStep.SteeringTarget;
        _waypointIndexBySlot[botSlot] = wpIdx;

        double distToFinal = Math.Sqrt((member.TargetX - x) * (member.TargetX - x) + (member.TargetY - y) * (member.TargetY - y));
        var phase = _phaseBySlot.GetValueOrDefault(botSlot, CtExecutionPhase.OPENING_DEPLOYMENT);
        if (wpIdx >= member.CertifiedRoute.DefensiveStagingWaypointIndex && phase == CtExecutionPhase.OPENING_DEPLOYMENT)
        {
            phase = CtExecutionPhase.DEFENSIVE_STAGING;
            _phaseBySlot[botSlot] = phase;
        }

        // Handoff atômico V4->V3 ao chegar no spot final certificado
        if (nextWp.IsFinalSpot && distToFinal <= PositioningV4CtRouteNavigator.FinalSpotArrivalRadius2D && !_handoffApprovedSlots.Contains(botSlot))
        {
            _handoffApprovedSlots.Add(botSlot);
            _phaseBySlot[botSlot] = CtExecutionPhase.DEFENSIVE_HOLD;
            _holdStartTickBySlot[botSlot] = tick;
            _safeTimeOwnerSlots.Remove(botSlot);
            LocalEdgeController.ResetSlot(botSlot, "HANDOFF");

            bool isFull5 = !IsDegraded && !_rotationExecutedThisPlan && _combatPreemptedSlots.Count == 0 && _leasedSlots.Count == 5 && ActivePlan.Members.Count == 5;
            TryEmitTeamHandoffIfReady(tick, ExecutionClassification, isFull5);
        }

        // Conclusão limpa somente após TODOS os slots ativos cumprirem dwell de 1.0s (64 ticks) no hold defensivo,
        // garantindo tempo de orientação e hold efetivo ao último CT a chegar (ex.: WINDOW_CONTROL).
        bool allActiveHeldMinDwell = _teamHandoffEmitted && _leasedSlots.Count > 0;
        if (allActiveHeldMinDwell)
        {
            foreach (int activeSlot in _leasedSlots)
            {
                if (!_holdStartTickBySlot.TryGetValue(activeSlot, out int activeHoldStart) || (tick - activeHoldStart) < 64)
                {
                    allActiveHeldMinDwell = false;
                    break;
                }
            }
        }
        if (allActiveHeldMinDwell)
        {
            CompletePlanCleanly(tick);
            return RecordAndReturnCommand(new CtBotTickCommand(botSlot, false, CtExecutionPhase.PLAN_COMPLETED, false, 0, 0, 0, false, "V4_CT_PLAN_COMPLETED"));
        }

        // Telemetria tick trace (amostragem a cada 8 ticks para manter baixa sobrecarga)
        if (Telemetry != null && (tick % 8 == 0))
        {
            Telemetry.TryEnqueueTickTrace(new
            {
                run_id = Telemetry.RunId,
                round = ActivePlan.RoundId,
                tick,
                plan_id = ActivePlan.CtTeamPlanId,
                plan_hash = ActivePlan.CtTeamPlanHash,
                degraded_execution_id = DegradedIdentity?.CtDegradedExecutionId,
                parent_plan_hash = ActivePlan.CtTeamPlanHash,
                slot = botSlot,
                role = member.Role.ToString(),
                subgroup = member.Subgroup.ToString(),
                phase = _phaseBySlot.GetValueOrDefault(botSlot, CtExecutionPhase.OPENING_DEPLOYMENT).ToString(),
                current_nav_area = currentNavAreaId,
                target_nav_area = nextWp.AreaId,
                waypoint_index = wpIdx,
                route_hash = member.CertifiedRoute.CtPhaseRouteHash,
                position = new[] { Math.Round(x, 1), Math.Round(y, 1), Math.Round(z, 1) },
                speed_2d = Math.Round(speed2D, 1),
                movement_owner = "POSITIONING_V4_CT_FULL_TEAM",
                weapon_owner = _weaponOwnerSlots.Contains(botSlot) ? "V4_CT_WEAPON" : "NONE",
                safetime_owner = _safeTimeOwnerSlots.Contains(botSlot) ? "V4_CT_SAFETIME" : "NONE",
                alive = true,
                valid = true,
                revalidation_state = "NONE",
                active_member_count = _leasedSlots.Count,
                coverage_state_hash = DegradedIdentity?.CoverageStateHash ?? ActivePlan.CtDistributionHash,
                handoff_state = _handoffApprovedSlots.Contains(botSlot) ? "HANDED_OFF" : "IN_TRANSIT",
            });
        }

        bool holdStop = _handoffApprovedSlots.Contains(botSlot);
        return RecordAndReturnCommand(new CtBotTickCommand(
            BotSlot: botSlot,
            V4Controlling: true,
            Phase: _phaseBySlot.GetValueOrDefault(botSlot, CtExecutionPhase.OPENING_DEPLOYMENT),
            HoldStop: holdStop,
            TargetX: nextWp.X,
            TargetY: nextWp.Y,
            TargetZ: nextWp.Z,
            RequirePrimarySwitch: isKnife,
            Reason: holdStop ? "CT_DEFENSIVE_HOLD_READY" : (nextWp.IsFinalSpot ? "CT_FINAL_SPOT_APPROACH" : edgeStep.Reason),
            UseInternalNavSteerFallback: edgeStep.UseInternalNavSteerFallback));
    }

    public void OnRoundEndOrUnload(int tick, string reason = "ROUND_END_CLEANUP")
    {
        if (ActivePlan != null && ActivePlan.IsShadowOnly)
        {
            ActivePlan = null;
            Telemetry?.PersistSummary(0, 0, 0, 0);
            if (reason == "PLUGIN_UNLOAD") Telemetry?.Dispose();
            return;
        }
        if (IsActive || _leasedSlots.Count > 0 || _activeReservations.Count > 0 || _weaponOwnerSlots.Count > 0 || _safeTimeOwnerSlots.Count > 0)
        {
            CancelAndRestoreUtilityAi(reason, tick);
        }
        else
        {
            Telemetry?.PersistSummary(0, 0, 0, 0);
        }
        if (reason == "PLUGIN_UNLOAD") Telemetry?.Dispose();
    }

    public void CancelAndRestoreUtilityAi(string reason, int tick)
    {
        int roundId = ActivePlan?.RoundId ?? 0;
        string planId = ActivePlan?.CtTeamPlanId ?? string.Empty;
        string? degId = DegradedIdentity?.CtDegradedExecutionId;
        LastCompletedSlots = Array.Empty<int>();
        ReleaseAllResources();
        if (Telemetry != null && !string.IsNullOrEmpty(planId))
        {
            Telemetry.PlansCancelled++;
            Telemetry.CollectiveCancellations++;
            Telemetry.CancellationsByReason[reason] = Telemetry.CancellationsByReason.GetValueOrDefault(reason) + 1;
            Telemetry.RecordEvent("V4_CT_PLAN_CANCELLED_UTILITY_RESTORED", roundId, tick, new
            {
                plan_id = planId,
                degraded_execution_id = degId,
                reason,
                cleanup_completed = true,
                active_leases_remaining = _leasedSlots.Count,
                active_reservations_remaining = _activeReservations.Count,
                active_weapon_owners_remaining = _weaponOwnerSlots.Count,
                active_safetime_owners_remaining = _safeTimeOwnerSlots.Count,
            });
            Telemetry.PersistSummary(_leasedSlots.Count, _activeReservations.Count, _weaponOwnerSlots.Count, _safeTimeOwnerSlots.Count);
        }
        ActivePlan = null;
        DegradedIdentity = null;
    }

    private void CompletePlanCleanly(int tick)
    {
        int roundId = ActivePlan?.RoundId ?? 0;
        string planId = ActivePlan?.CtTeamPlanId ?? string.Empty;
        bool isFull5 = !IsDegraded && !_rotationExecutedThisPlan && _combatPreemptedSlots.Count == 0 && ActivePlan != null && _leasedSlots.Count == 5 && ActivePlan.Members.Count == 5;
        string classification = _rotationExecutedThisPlan && !IsDegraded
            ? "ACTIVE_TEAM_AFTER_AUTHORIZED_ROTATION"
            : (_combatPreemptedSlots.Count > 0 && !IsDegraded
                ? "ACTIVE_TEAM_AFTER_COMBAT_PREEMPTION"
                : ExecutionClassification);
        string? degId = DegradedIdentity?.CtDegradedExecutionId;
        LastCompletedSlots = _leasedSlots.Count > 0 ? _leasedSlots.OrderBy(s => s).ToArray() : Array.Empty<int>();
        ReleaseAllResources();
        if (Telemetry != null && !string.IsNullOrEmpty(planId))
        {
            Telemetry.PlansCompleted++;
            if (isFull5) Telemetry.FullTeamCompletions++;
            else Telemetry.DegradedCompletions++;
            Telemetry.RecordEvent("V4_CT_PLAN_COMPLETED", roundId, tick, new
            {
                plan_id = planId,
                degraded_execution_id = degId,
                execution_classification = classification,
                is_full_5_of_5_completion = isFull5,
                cleanup_completed = true,
                active_leases_remaining = _leasedSlots.Count,
                active_reservations_remaining = _activeReservations.Count,
                active_weapon_owners_remaining = _weaponOwnerSlots.Count,
                active_safetime_owners_remaining = _safeTimeOwnerSlots.Count,
            });
            Telemetry.PersistSummary(_leasedSlots.Count, _activeReservations.Count, _weaponOwnerSlots.Count, _safeTimeOwnerSlots.Count);
        }
        ActivePlan = null;
        DegradedIdentity = null;
    }

    private void SyncR2Telemetry()
    {
        if (Telemetry == null) return;
        Telemetry.EdgeProfileActivations = LocalEdgeController.EdgeProfileActivations;
        Telemetry.DirectEdgeActivations = LocalEdgeController.DirectEdgeActivations;
        Telemetry.AlternativeRouteActivations = LocalEdgeController.AlternativeRouteActivations;
        Telemetry.LocalRecoveryAttempts = LocalEdgeController.LocalRecoveryAttempts;
        Telemetry.LocalRecoverySuccesses = LocalEdgeController.LocalRecoverySuccesses;
        Telemetry.EdgeFailures = LocalEdgeController.EdgeFailures;
        Telemetry.EdgeStateResets = LocalEdgeController.EdgeStateResets;
        Telemetry.DoubleAdvanceViolations = LocalEdgeController.DoubleAdvanceViolations;
        Telemetry.RemainingDeadlineRejections = LocalEdgeController.RemainingDeadlineRejections;
        Telemetry.ProfileReentryAfterConfirmCount = LocalEdgeController.ProfileReentryAfterConfirmCount;
        Telemetry.ProfileDuplicateActivationCount = LocalEdgeController.ProfileDuplicateActivationCount;
        Telemetry.StaleProfileInstanceCount = LocalEdgeController.StaleProfileInstanceCount;
        Telemetry.SpawnDepartureWaveReleases = DepartureScheduler.WaveReleases;
        Telemetry.SpawnDepartureHoldTicks = DepartureScheduler.HoldTicksIssued;
        Telemetry.SpawnDynamicCollisionsPrevented = DepartureScheduler.SpawnDynamicCollisionsPrevented;
        Telemetry.FalseTraversalConfirmations = LocalEdgeController.FalseTraversalConfirmations;
        Telemetry.SameCorridorSimultaneousReleases = DepartureScheduler.SameCorridorSimultaneousReleases;
        Telemetry.ExitCorridorConfirmations = LocalEdgeController.ExitCorridorConfirmations;
        Telemetry.BacktrackRejections = LocalEdgeController.BacktrackRejections;
        Telemetry.MarketEntry1557Activations = LocalEdgeController.MarketEntry1557Activations;
        Telemetry.EgressCapacityViolations = TeamSpawnEgress.EgressCapacityViolations;
        Telemetry.SimultaneousFunnelOccupancyViolations = TeamSpawnEgress.SimultaneousFunnelOccupancyViolations;
        Telemetry.EgressMembersDiverged = TeamSpawnEgress.EgressMembersDiverged;
        Telemetry.EgressMembersCleared = TeamSpawnEgress.EgressMembersCleared;
        Telemetry.EgressHoldTicks = TeamSpawnEgress.EgressHoldTicks;
        Telemetry.EgressFailures = TeamSpawnEgress.EgressFailures;
    }

    private void ReleaseAllResources()
    {
        SyncR2Telemetry();
        LocalEdgeController.ResetAll("RELEASE_ALL_RESOURCES");
        DepartureScheduler.Reset();
        TeamSpawnEgress.Reset();
        _activeRouteOverrideBySlot.Clear();
        _liveBotStateBySlot.Clear();
        _leasedSlots.Clear();
        _weaponOwnerSlots.Clear();
        _safeTimeOwnerSlots.Clear();
        _activeReservations.Clear();
        _tombstonedSlots.Clear();
        _combatPreemptedSlots.Clear();
        _phaseBySlot.Clear();
        _waypointIndexBySlot.Clear();
        _holdStartTickBySlot.Clear();
        _revalidationBySlot.Clear();
        _lastHoldStopBySlot.Clear();
        _handoffApprovedSlots.Clear();
        _teamHandoffEmitted = false;
        _rotationExecutedThisPlan = false;
    }
}
