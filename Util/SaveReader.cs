using HorrorSolitaire.Stores;
using OccludeSolver.Format;
using Sirenix.Serialization;
using System.Text;
using System.Text.RegularExpressions;
using Tributary.Save.Data;

namespace OccludeSolver.Util;

// Here we are using Occlude game dlls to parse the save file. This can be a mid-deal file as well as the start of the deal.
// We chose to return parsed data in a custom human-readable format so that it's easy to mock up such data during debugging.
// Here is what the parsing results of a start of the deal look like:
// -----------------------------------------------
// Column 1: 6h, 8s
// Column 2: qs, jd, 3d
// Column 3: 3s, 4h, 5h, jh
// Column 4: 9s, 2h, js, 2s, 8h
// Column 5: 5d, 7c, 4s, 4d, qh, 9c
// Column 6: 5c, 8d, 6d, 10h, qd, 6s, 8c
// Column 7: 10d, 7h, qc, 6c, 3c, 7s, 4c, 10c
// Column 8: 2c, jc, 3h, 9d, 2d, 5s, 7d, 10s, 9h
// Purgatory:
// Foundation Clubs; High: kc, Low: ac, Final:
// Foundation Diamonds; High: kd, Low: ad, Final:
// Foundation Hearts; High: kh, Low: ah, Final:
// Foundation Spades; High: ks, Low: as, Final:
// Targets: jc, jd, 6h, 3s
// Ritual: stub-east
// Next suit: diamonds
// Purgatory used: yes
// -----------------------------------------------
// If this is story mode, the Purgatory line will always have a comma, even if there are no cards in one or both purgatories,
// this is used as the story mode indicator

internal static partial class SaveReader
{
    internal static string? ReadSave(byte[] data, DynamicRitual? dynamicRitualOverride, out int? seed)
    {
        SaveData saveData = SerializationUtility.DeserializeValue<SaveData>(data, DataFormat.JSON);
        // The deal's seed is recorded by the round's first step. Hand-made saves may omit it.
        seed = saveData.FetchAll<GameStep>()?.OfType<StartGameStep>().FirstOrDefault()?.Seed;
        List<CardStack> list = saveData.FetchAll<CardStack>();
        List<TableauStack> tableauList = [.. list.OfType<TableauStack>()];
        List<PurgatoryStack> purgatoryList = [.. list.OfType<PurgatoryStack>()];
        List<FoundationStack> foundationList = [.. list.OfType<FoundationStack>()];
        Ritual? ritual = saveData.FetchAll<Ritual>()?.FirstOrDefault();

        if (ritual == null)
        {
            return null;
        }

        // If there is no deal in progress we will return null
        if (!CheckDealExistsInSave(tableauList))
        {
            return null;
        }

        StringBuilder sbState = new();

        GetTableaux(tableauList, sbState);
        GetPurgatories(purgatoryList, sbState);
        GetFoundations(foundationList, sbState);
        GetRitual(ritual, saveData.FetchAll<GameStep>() ?? [], purgatoryList, dynamicRitualOverride, sbState);
        return sbState.ToString();
    }

    private static void GetRitual(Ritual ritual, List<GameStep> steps, List<PurgatoryStack> slots,
        DynamicRitual? dynamicRitualOverride, StringBuilder sbState)
    {
        DynamicRitual saveDynamicRitual = steps.OfType<StartGameStep>().Any(s => s.IsTutorial)
            ? DynamicRitual.None
            : (ritual.RitualArchetypeId, ritual.Cardinal) switch
            {
                ("the-magician", Cardinal.West) => DynamicRitual.MagicianWest,
                ("the-coffin", Cardinal.West) => DynamicRitual.CoffinWest,
                ("the-interchange", Cardinal.East) => DynamicRitual.StubEast,
                _ => DynamicRitual.None,
            };
        DynamicRitual dynamicRitual = dynamicRitualOverride ?? saveDynamicRitual;
        // When simulating a different dynamic ritual, the save's targets are not its choices.
        List<string> targets = dynamicRitual == saveDynamicRitual || dynamicRitual == DynamicRitual.None ? [.. ritual.TargetCards] : [];
        var transfers = steps.OfType<MoveCardGameStep>().ToList();
        var visits = transfers.Where(m => slots.Any(slot => slot.Id == m.ToStackId));
        DynamicRitualHistory history = new(dynamicRitual);
        if (dynamicRitual == DynamicRitual.MagicianWest)
        {
            var undone = steps.OfType<UndoGameStep>().Select(step => step.UndoneMove).ToHashSet();
            int count = 0;
            foreach (var move in transfers.Where(move => !undone.Contains(move.IntId)))
            {
                // Also recover the choices when simulating this dynamic ritual on another save.
                string suit = Formatting.SuitNames[count % 4];
                if (move.ToStackId == $"FoundationStack_{suit}") RecordFirstChoice(move.CardId);
                count++;
            }
            history = history with { NextSuit = count % 4 };
        }
        else if (dynamicRitual == DynamicRitual.CoffinWest)
        {
            // A visit sticks even if undone. Prefer the game's recorded choice.
            foreach (var visit in visits) RecordFirstChoice(visit.CardId);
        }
        else if (dynamicRitual == DynamicRitual.StubEast)
        {
            history = history with { PurgatoryUsed = visits.Any() };
        }
        GetTargetCards(targets, sbState);
        sbState.Append(history);

        void RecordFirstChoice(string cardId)
        {
            string suit = cardId.Split('-')[^1];
            if (!targets.Any(card => card.EndsWith(suit, StringComparison.Ordinal))) targets.Add(cardId);
        }
    }

    private static bool CheckDealExistsInSave(List<TableauStack> tableauList)
    {
        return tableauList.Find(x => x.Id == "TableauStack_0") != null;
    }

    private static void GetTableaux(List<TableauStack> tableauList, StringBuilder sbState)
    {
        for (int i = 0; i < 8; i++)
        {
            TableauStack ts = tableauList.Find(x => x.Id == $"TableauStack_{i}") ?? throw new ApplicationException($"TableauStack_{i} is not found in the save file");
            sbState.Append($"Column {i + 1}: ");
            for (int j = 0; j < ts.Cards.Count; j++)
            {
                sbState.Append(CardSaveNameToAbbr(ts.Cards[j]));
                if (j < ts.Cards.Count - 1)
                {
                    sbState.Append(", ");
                }
            }
            sbState.AppendLine();
        }
    }

    private static void GetFoundations(List<FoundationStack> foundationList, StringBuilder sbState)
    {
        string[] suits = ["Clubs", "Diamonds", "Hearts", "Spades"];
        foreach (string suit in suits)
        {
            FoundationStack fs = foundationList.Find(x => x.Id == $"FoundationStack_{suit}") ?? throw new ApplicationException($"FoundationStack_{suit} is not found in the save file");
            string high = CardSaveNameToAbbr(fs.HighCards[^1]);
            string low = CardSaveNameToAbbr(fs.LowCards[^1]);
            string final = fs.FinalCardId == null ? "" : CardSaveNameToAbbr(fs.FinalCardId);

            sbState.AppendLine($"Foundation {suit}; High: {high}, Low: {low}, Final: {final}");
        }
    }

    private static void GetPurgatories(List<PurgatoryStack> purgatoryList, StringBuilder sbState)
    {
        sbState.Append("Purgatory: ");
        PurgatoryStack? ps = purgatoryList.Find(x => x.Id == "PurgatoryStack_0") ?? throw new ApplicationException("PurgatoryStack_0 is not found in the save file");
        sbState.Append(ps.CardId == null ? "" : CardSaveNameToAbbr(ps.CardId));
        ps = purgatoryList.Find(x => x.Id == "PurgatoryStack_1");
        if (ps == null)
        {
            sbState.AppendLine();
            return;
        }
        sbState.Append(',');
        sbState.AppendLine(ps.CardId == null ? "" : CardSaveNameToAbbr(ps.CardId));

    }

    private static void GetTargetCards(List<string> ritualTargetCards, StringBuilder sbState)
    {
        sbState.Append("Targets: ");
        for (int j = 0; j < ritualTargetCards.Count; j++)
        {
            string targetCard = ritualTargetCards[j];
            sbState.Append(CardSaveNameToAbbr(targetCard));
            if (j < ritualTargetCards.Count - 1)
            {
                sbState.Append(", ");
            }
        }
        sbState.AppendLine();
    }

    private static string CardSaveNameToAbbr(string s)
    {
        Regex r = CardRegex();
        Match m = r.Match(s);

        string rank = m.Groups["rank"].Value;
        string suit = m.Groups["suit"].Value;

        Dictionary<string, string> dict = new()
        {
            { "King", "k" },
            { "Queen", "q" },
            { "Jack", "j" },
            { "Ten", "10" },
            { "Nine", "9" },
            { "Eight", "8" },
            { "Seven", "7" },
            { "Six", "6" },
            { "Five", "5" },
            { "Four", "4" },
            { "Three", "3" },
            { "Two", "2" },
            { "Ace", "a" },
            // Not all consoles support displaying unicode for card suits
            // I thought it was a cool idea initially, but with the fonts I'm using
            // it just does not look good
            //{ "Hearts", "\u2665" },
            //{ "Diamonds", "\u2666" },
            //{ "Spades", "\u2660" },
            //{ "Clubs", "\u2663" },
            { "Spades", "s" },
            { "Hearts", "h" },
            { "Diamonds", "d" },
            { "Clubs", "c" },
        };

        return $"{dict[rank]}{dict[suit]}";
    }

    [GeneratedRegex(@"(?<rank>\w+)-of-(?<suit>\w+)")]
    private static partial Regex CardRegex();
}
