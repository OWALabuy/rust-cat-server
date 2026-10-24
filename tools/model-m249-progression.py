#!/usr/bin/env python3
"""Offline B16 design proposal; no server access, prices or player data writes."""
import argparse
import json
import math
from pathlib import Path

# Confirmed: cap at 20x; one main gun plus donors fits 24 base main slots.
# Current level, donor and fee schedules are accepted for the first trial.
MAIN_SLOTS = 24
LEVELS = ((2, 2, 300), (3, 4, 500), (4, 6, 700), (5, 8, 1000),
          (6, 10, 1500), (8, 14, 1800), (10, 18, 2200), (12, 22, 3000),
          (15, 23, 5000), (20, 23, 14000))
SCENARIOS = (("中等预算", 400, 3), ("活跃预算", 1000, 6), ("高预算", 2000, 12))


def simulate(daily_coins, daily_guns, combat_share=0.6, horizon=14, start_delay=1,
             team_members=1):
    """Continuous expected-value model; guns may be fractional, never real items.

    Daily coin budget is after tickets, supplies and other planned purchases,
    with all donor M249 retained. Multipliers only shorten the combat portion
    of the acquisition loop. Both acquisition rates share that speedup, an
    intentionally optimistic feedback case; fixed cooldowns are not bypassed.
    Budgets are totals for the team, not multiplied by member count. Each event
    equips every member at that level; concentrating resources on one gun can
    produce different timing. One starting main gun per member is assumed.
    """
    values = (daily_coins, daily_guns, combat_share, horizon, start_delay)
    if not all(math.isfinite(v) for v in values):
        raise ValueError("All inputs must be finite")
    if daily_coins < 0 or daily_guns < 0 or not 0 <= combat_share <= 1:
        raise ValueError("Budgets must be nonnegative and combat share in [0,1]")
    if not 0 <= start_delay <= horizon or horizon <= 0:
        raise ValueError("Require 0 <= start delay <= horizon and horizon > 0")
    if isinstance(team_members, bool) or not isinstance(team_members, int) or team_members < 1:
        raise ValueError("Team members must be a positive integer")
    t, coins, guns, damage = start_delay, 0.0, 0.0, 1
    earned_coins = earned_guns = 0.0
    spent_coins = spent_guns = 0
    events = []

    def accrue(duration, speed):
        nonlocal coins, guns, earned_coins, earned_guns
        dc, dg = duration * daily_coins * speed, duration * daily_guns * speed
        coins += dc
        guns += dg
        earned_coins += dc
        earned_guns += dg

    for next_damage, fee_guns, fee_coins in LEVELS:
        fee_guns *= team_members
        fee_coins *= team_members
        speed = 1 / (1 - combat_share + combat_share / damage)
        coin_wait = (max(0, fee_coins - coins) / (daily_coins * speed)
                     if daily_coins else math.inf)
        gun_wait = (max(0, fee_guns - guns) / (daily_guns * speed)
                    if daily_guns else math.inf)
        wait = max(coin_wait, gun_wait)
        if t + wait > horizon:
            accrue(horizon - t, speed)
            t = horizon
            break
        accrue(wait, speed)
        t += wait
        coins -= fee_coins
        guns -= fee_guns
        spent_coins += fee_coins
        spent_guns += fee_guns
        damage = next_damage
        events.append(dict(day=t, multiplier=damage, coins=spent_coins,
                           guns=spent_guns, earned_coins=earned_coins,
                           earned_guns=earned_guns))
    if t < horizon:
        accrue(horizon - t, 1 / (1 - combat_share + combat_share / damage))
    assert math.isclose(earned_coins, spent_coins + coins, abs_tol=1e-6)
    assert math.isclose(earned_guns, spent_guns + guns, abs_tol=1e-6)
    assert coins >= -1e-6 and guns >= -1e-6
    return dict(daily_coins=daily_coins, daily_guns=daily_guns, team_members=team_members,
                combat_share=combat_share, horizon=horizon, start_delay=start_delay,
                events=events, final_multiplier=damage, spent_coins=spent_coins,
                spent_guns=spent_guns, earned_coins=earned_coins,
                earned_guns=earned_guns, remaining_coins=max(0, coins),
                remaining_guns=max(0, guns))


def chance_at_least(n, target, p=1 / 12):
    """Independent native crate draws, before capacity and player allocation."""
    if target <= 0:
        return 1.0
    probability = (1 - p) ** n
    below = probability
    for k in range(1, min(n + 1, target)):
        probability *= (n - k + 1) / k * p / (1 - p)
        below += probability
    return min(1, max(0, 1 - below))


def costs():
    guns = coins = 0
    rows = []
    for damage, dg, dc in LEVELS:
        guns += dg
        coins += dc
        raids = next(n for n in range(1, 1000)
                     if chance_at_least(27 * n, guns) >= 0.9)
        rows.append(dict(multiplier=damage, extra_guns=dg, coin_fee=dc,
                         total_guns=guns, total_coins=coins,
                         full_condition_sale_forgone=guns * 40,
                         elite_tank_runs_at_mean=guns / 2.25,
                         elite_tank_runs_90_percent=raids))
    return rows


def self_check():
    assert sum(g for _, g, _ in LEVELS) == 130
    assert sum(c for _, _, c in LEVELS) == 30000
    assert all(1 + guns <= MAIN_SLOTS for _, guns, _ in LEVELS)
    assert LEVELS[-1][0] == 20
    assert simulate(1000000, 1000000)["final_multiplier"] == 20
    assert simulate(0, 3)["final_multiplier"] == 1
    assert simulate(400, 0)["remaining_coins"] == 5200
    assert simulate(400, 3, horizon=1)["spent_guns"] == 0
    plain = simulate(1000, 6, combat_share=0)
    assert math.isclose(plain["events"][0]["day"], 1 + 2 / 6)
    assert math.isclose(plain["events"][6]["day"], 1 + 62 / 6)
    assert plain["final_multiplier"] == 10
    pooled = simulate(4000, 24, combat_share=0, team_members=4)
    assert pooled["final_multiplier"] == plain["final_multiplier"]
    for single, team in zip(plain["events"], pooled["events"]):
        assert math.isclose(single["day"], team["day"])
        assert team["coins"] == single["coins"] * 4
        assert team["guns"] == single["guns"] * 4
    assert simulate(1000, 6, combat_share=0, team_members=4)["final_multiplier"] == 4
    assert math.isclose(chance_at_least(1, 1), 1 / 12)
    assert math.isclose(chance_at_least(27, 1), 1 - (11 / 12) ** 27)
    for c, g in ((0, 0), (200, 1.5), (400, 3), (1000, 6), (2000, 12), (2500, 15)):
        previous = 1
        for f in (0, 0.4, 0.6, 0.8, 1):
            result = simulate(c, g, f)
            assert result["final_multiplier"] >= previous
            previous = result["final_multiplier"]
    for row in costs():
        n, target = row["elite_tank_runs_90_percent"], row["total_guns"]
        assert chance_at_least(27 * n, target) >= 0.9
        assert chance_at_least(27 * (n - 1), target) < 0.9


def chart(path, results):
    import matplotlib
    matplotlib.use("Agg")
    import matplotlib.pyplot as plt
    from matplotlib.font_manager import FontProperties
    font = Path("/usr/share/fonts/opentype/noto/NotoSansCJK-Regular.ttc")
    if font.exists():
        plt.rcParams["font.family"] = FontProperties(fname=font).get_name()
    plt.rcParams.update({"svg.fonttype": "none", "svg.hashsalt": "m249-progression-v1",
                         "axes.unicode_minus": False, "font.size": 10})
    fig, axes = plt.subplots(3, 1, figsize=(9.2, 9.2), sharex=True,
                             constrained_layout=True)
    colors = ("#2379b0", "#bc681d", "#26794d")
    for result, color in zip(results, colors):
        events = result["events"]
        end = result["horizon"]
        days = [0, result["start_delay"]] + [e["day"] for e in events] + [end]
        multipliers = [1, 1] + [e["multiplier"] for e in events] + [result["final_multiplier"]]
        scope = f'{result["team_members"]}人全队' if result["team_members"] > 1 else '单人'
        label = f'{result["name"]}（{scope}）：起始 {result["daily_coins"]} 币和 {result["daily_guns"]} 把/天'
        axes[0].step(days, multipliers, where="post", color=color, label=label)
        for ax, key, spent, earned in ((axes[1], "coins", "spent_coins", "earned_coins"),
                                      (axes[2], "guns", "spent_guns", "earned_guns")):
            values = [0, 0] + [e[key] for e in events] + [result[spent]]
            incomes = [0, 0] + [e[earned] for e in events] + [result[earned]]
            ax.step(days, values, where="post", color=color)
            ax.plot(days, incomes, color=color, linestyle="--", alpha=0.7)
    for ax, label in zip(axes, ("武器伤害倍率", "累计猫币/币", "累计普通 M249/把")):
        ax.set_ylabel(label)
        ax.grid(alpha=0.18)
        ax.set_xlim(0, max(r["horizon"] for r in results))
        ax.set_ylim(bottom=0)
        ax.spines[["top", "right"]].set_visible(False)
    axes[0].legend(loc="upper left", frameon=False)
    axes[0].set_title("半月档升级曲线提案：战斗占获取循环的 60%")
    axes[1].set_title("实线：累计升级消耗；虚线：累计获得的可投入资源", fontsize=10)
    axes[2].set_xlabel("开档后经过时间/天（假设第 1 天末获得主枪后开始积累）")
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    if path.suffix.lower() == ".svg":
        fig.savefig(path, metadata={"Date": None})
        path.write_text("\n".join(line.rstrip() for line in path.read_text().splitlines()) + "\n")
    else:
        fig.savefig(path)
    plt.close(fig)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--self-check", action="store_true")
    parser.add_argument("--chart", type=Path)
    parser.add_argument("--combat-share", type=float, default=0.6)
    parser.add_argument("--daily-coins", type=float)
    parser.add_argument("--daily-m249", type=float)
    parser.add_argument("--team-members", type=int, default=1,
                        help="Equip every member; daily budgets are shared team totals")
    args = parser.parse_args()
    if args.self_check:
        self_check()
        print("PASS: cost totals, 24-slot input limit, 20x cap, conservation, shared team budgets, milestones, feedback and binomial tails")
        return
    if (args.daily_coins is None) != (args.daily_m249 is None):
        parser.error("Supply both --daily-coins and --daily-m249")
    scenarios = SCENARIOS if args.daily_coins is None else (("自定义预算", args.daily_coins, args.daily_m249),)
    results = [dict(name=name, **simulate(c, g, args.combat_share, team_members=args.team_members))
               for name, c, g in scenarios]
    if args.chart:
        if args.combat_share != 0.6:
            parser.error("The annotated reference chart uses --combat-share 0.6")
        chart(args.chart, results)
        print(args.chart)
    else:
        print(json.dumps(dict(status="level, donor and fee schedules accepted for first trial; not deployed", costs=costs(), scenarios=results),
                         ensure_ascii=False, indent=2))


if __name__ == "__main__":
    main()
