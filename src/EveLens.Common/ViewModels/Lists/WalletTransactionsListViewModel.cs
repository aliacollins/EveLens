// EveLens — Character Intelligence for EVE Online
// Copyright © 2006-2021 EVEMon Development Team, © 2025-2026 Alia Collins
// Built with Claude Code (Anthropic)
// Licensed under GPL v2 — see LICENSE for details

using System;
using System.Collections.Generic;
using System.Linq;
using EveLens.Common.Enumerations.UISettings;
using EveLens.Common.Events;
using EveLens.Common.Extensions;
using EveLens.Common.Models;
using EveLens.Common.SettingsObjects;
using EveLens.Core.Interfaces;

namespace EveLens.Common.ViewModels.Lists
{
    /// <summary>
    /// ViewModel for the character wallet transactions list.
    /// </summary>
    public sealed class WalletTransactionsListViewModel : ListViewModel<WalletTransaction, WalletTransactionColumn, WalletTransactionGrouping>
    {
        private const string SortKey = "WalletTransactions";

        private decimal _netCredit;

        public WalletTransactionsListViewModel(IEventAggregator eventAggregator, IDispatcher? dispatcher = null)
            : this(eventAggregator, dispatcher, sortStore: null)
        {
        }

        /// <param name="sortStore">Where the sort is remembered, or null to not remember it.</param>
        public WalletTransactionsListViewModel(IEventAggregator eventAggregator, IDispatcher? dispatcher,
            ListSortStore? sortStore)
            : base(eventAggregator, dispatcher)
        {
            // Newest first until the user picks another sort
            InitializeSort(SortKey, WalletTransactionColumn.Date, defaultAscending: false, sortStore);
            SubscribeForCharacter<CharacterWalletTransactionsUpdatedEvent>(e => Refresh());
            Subscribe<SettingsChangedEvent>(e => Refresh());
            Subscribe<ConquerableStationListUpdatedEvent>(e => Refresh());
            PropertyChanged += (_, e) => { if (e.PropertyName == nameof(Items)) UpdateNetCredit(); };
        }

        public WalletTransactionsListViewModel() : base()
        {
            InitializeSort(SortKey, WalletTransactionColumn.Date, defaultAscending: false, ListSortStore.CreateDefault());
            SubscribeForCharacter<CharacterWalletTransactionsUpdatedEvent>(e => Refresh());
            Subscribe<SettingsChangedEvent>(e => Refresh());
            Subscribe<ConquerableStationListUpdatedEvent>(e => Refresh());
            PropertyChanged += (_, e) => { if (e.PropertyName == nameof(Items)) UpdateNetCredit(); };
        }

        /// <summary>
        /// Gets the net credit (sum of all filtered item credits).
        /// </summary>
        public decimal NetCredit
        {
            get => _netCredit;
            private set => SetProperty(ref _netCredit, value);
        }

        protected override IEnumerable<WalletTransaction> GetSourceItems()
        {
            if (Character is not CCPCharacter ccp)
                return Array.Empty<WalletTransaction>();

            return ccp.WalletTransactions;
        }

        protected override bool MatchesFilter(WalletTransaction x, string filter)
        {
            return x.ItemName.Contains(filter, ignoreCase: true) ||
                   x.ClientName.Contains(filter, ignoreCase: true) ||
                   x.Station.Name.Contains(filter, ignoreCase: true) ||
                   x.Station.SolarSystemChecked.Name.Contains(filter, ignoreCase: true) ||
                   x.Station.SolarSystemChecked.Constellation.Name.Contains(filter, ignoreCase: true) ||
                   x.Station.SolarSystemChecked.Constellation.Region.Name.Contains(filter, ignoreCase: true);
        }

        protected override int CompareItems(WalletTransaction x, WalletTransaction y, WalletTransactionColumn column)
        {
            return column switch
            {
                WalletTransactionColumn.Date => x.Date.CompareTo(y.Date),
                WalletTransactionColumn.ItemName => string.Compare(x.ItemName, y.ItemName, StringComparison.OrdinalIgnoreCase),
                WalletTransactionColumn.Price => x.Price.CompareTo(y.Price),
                WalletTransactionColumn.Quantity => x.Quantity.CompareTo(y.Quantity),
                WalletTransactionColumn.Credit => x.Credit.CompareTo(y.Credit),
                WalletTransactionColumn.Client => string.Compare(x.ClientName, y.ClientName, StringComparison.OrdinalIgnoreCase),
                WalletTransactionColumn.Station => string.Compare(x.Station.Name, y.Station.Name, StringComparison.OrdinalIgnoreCase),
                WalletTransactionColumn.SolarSystem => string.Compare(x.Station.SolarSystemChecked.Name, y.Station.SolarSystemChecked.Name, StringComparison.OrdinalIgnoreCase),
                WalletTransactionColumn.Region => string.Compare(x.Station.SolarSystemChecked.Constellation.Region.Name, y.Station.SolarSystemChecked.Constellation.Region.Name, StringComparison.OrdinalIgnoreCase),
                _ => 0
            };
        }

        protected override string GetGroupKey(WalletTransaction item, WalletTransactionGrouping grouping)
        {
            return grouping switch
            {
                WalletTransactionGrouping.Date or WalletTransactionGrouping.DateDesc => item.Date.ToShortDateString(),
                WalletTransactionGrouping.ItemType or WalletTransactionGrouping.ItemTypeDesc => item.ItemName,
                WalletTransactionGrouping.Client or WalletTransactionGrouping.ClientDesc => item.ClientName,
                WalletTransactionGrouping.Location or WalletTransactionGrouping.LocationDesc => item.Station.Name,
                _ => string.Empty
            };
        }

        protected override DateTime GetItemTimestamp(WalletTransaction item) => item.Date;

        private void UpdateNetCredit()
        {
            NetCredit = Items.Count > 0
                ? Items.Sum(i => i.Credit)
                : 0m;
        }
    }
}
