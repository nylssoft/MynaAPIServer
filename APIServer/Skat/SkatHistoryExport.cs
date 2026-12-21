/*
    Myna API Server
    Copyright (C) 2020-2026 Niels Stockfleth

    This program is free software: you can redistribute it and/or modify
    it under the terms of the GNU General Public License as published by
    the Free Software Foundation, either version 3 of the License, or
    (at your option) any later version.

    This program is distributed in the hope that it will be useful,
    but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
    GNU General Public License for more details.

    You should have received a copy of the GNU General Public License
    along with this program.  If not, see <http://www.gnu.org/licenses/>.
*/
using APIServer.Skat.Core;
using APIServer.Skat.Model;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace APIServer.Skat
{
    internal static class SkatHistoryExport
    {
        private static readonly HashSet<string> GameLabels = new HashSet<string>(StringComparer.Ordinal)
        {
            "TEXT_NULL", "TEXT_GRAND", "TEXT_CLUBS", "TEXT_SPADES", "TEXT_HEARTS", "TEXT_DIAMONDS",
            "TEXT_OUVERT", "TEXT_HAND", "TEXT_SCHNEIDER_SAID", "TEXT_SCHWARZ_SAID"
        };

        private static readonly Regex LegacyGameText = new Regex(
            @"\A(?:Grand|Null|Kreuz|Pik|Herz|Karo)(?: Hand| Ouvert| Schneider Angesagt| Schwarz Angesagt)*\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly List<Card> Deck = Card.GenerateDeck();

        public static GameHistoryModel Anonymize(string json)
        {
            var history = JsonSerializer.Deserialize<GameHistoryModel>(json)
                ?? throw new InvalidOperationException("The stored Skat history is null.");
            if (history.GameText == null || history.GameText.Length > 0 && !LegacyGameText.IsMatch(history.GameText) ||
                history.GameTextLabels == null || history.GameTextLabels.Any(label => label == null || !GameLabels.Contains(label)) ||
                history.PlayerCards == null || history.Skat == null || history.Back == null || history.Played == null)
            {
                throw new InvalidOperationException("The stored Skat history has an invalid format.");
            }

            var players = new Dictionary<string, string>(StringComparer.Ordinal);
            string AnonymousPlayer(string name)
            {
                if (string.IsNullOrEmpty(name))
                {
                    throw new InvalidOperationException("The stored Skat history has a missing player name.");
                }
                if (!players.TryGetValue(name, out var anonymous))
                {
                    anonymous = $"player{players.Count + 1}";
                    players.Add(name, anonymous);
                }
                return anonymous;
            }

            CardModel AnonymousCard(CardModel card)
            {
                if (card == null || card.OrderNumber < 0 || card.OrderNumber >= Deck.Count)
                {
                    throw new InvalidOperationException("The stored Skat history has an invalid card.");
                }
                var original = Deck[card.OrderNumber];
                return new CardModel { OrderNumber = original.InternalNumber, Color = original.Color.ToString(), Value = original.Value.ToString() };
            }

            var result = new GameHistoryModel
            {
                GameText = history.GameText,
                GameTextLabels = history.GameTextLabels.ToList(),
                GamePlayerScore = history.GamePlayerScore,
                GameValue = history.GameValue
            };
            foreach (var hand in history.PlayerCards)
            {
                if (hand == null || hand.Cards == null)
                {
                    throw new InvalidOperationException("The stored Skat history has an invalid hand.");
                }
                result.PlayerCards.Add(new PlayerCardsModel { PlayerName = AnonymousPlayer(hand.PlayerName), Cards = hand.Cards.Select(AnonymousCard).ToList() });
            }
            result.GamePlayerName = string.IsNullOrEmpty(history.GamePlayerName) ? "" : AnonymousPlayer(history.GamePlayerName);
            result.Skat = history.Skat.Select(AnonymousCard).ToList();
            result.Back = history.Back.Select(AnonymousCard).ToList();
            foreach (var play in history.Played)
            {
                if (play == null)
                {
                    throw new InvalidOperationException("The stored Skat history has an invalid play.");
                }
                result.Played.Add(new PlayedCardModel { Player = AnonymousPlayer(play.Player), Card = AnonymousCard(play.Card) });
            }
            return result;
        }
    }
}
