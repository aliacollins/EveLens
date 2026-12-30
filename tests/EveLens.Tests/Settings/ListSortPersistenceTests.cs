// EveLens — Character Intelligence for EVE Online
// Copyright © 2006-2021 EVEMon Development Team, © 2025-2026 Alia Collins
// Built with Claude Code (Anthropic)
// Licensed under GPL v2 — see LICENSE for details

using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using EveLens.Common.Helpers;
using EveLens.Common.Models;
using EveLens.Common.Serialization.Eve;
using EveLens.Common.Serialization.Settings;
using EveLens.Common.Services;
using EveLens.Common.SettingsObjects;
using EveLens.Common.ViewModels;
using EveLens.Common.ViewModels.Lists;
using EveLens.Core;
using EveLens.Core.Interfaces;
using EveLens.Tests.TestDoubles;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace EveLens.Tests.Settings
{
    /// <summary>
    /// Lists that opt in remember their sort across visits and restarts (issue #181).
    /// </summary>
    [Collection("AppServices")]
    public sealed class ListSortPersistenceTests : IDisposable
    {
        private const string TransactionsKey = "WalletTransactions";

        private readonly string _tempDir;
        private readonly IApplicationPaths _originalPaths;
        private readonly ITraceService _originalTrace;
        private readonly INameResolver _originalNames;
        private readonly IStationResolver _originalStations;
        private UISettings _ui = new();
        private int _saveCount;

        public ListSortPersistenceTests()
        {
            _originalPaths = ServiceLocator.ApplicationPaths;
            _originalTrace = ServiceLocator.TraceService;
            _originalNames = ServiceLocator.NameResolver;
            _originalStations = ServiceLocator.StationResolver;

            // Settings files go to a temporary folder, never the user's own
            _tempDir = Path.Combine(Path.GetTempPath(), "evelens-sort-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
            var paths = Substitute.For<IApplicationPaths>();
            paths.DataDirectory.Returns(_tempDir);
            AppServices.SetApplicationPaths(paths);
            AppServices.SyncToServiceLocator();
            SettingsFileManager.EnsureDirectoriesExist();

            ServiceLocator.NameResolver = Substitute.For<INameResolver>();
            ServiceLocator.StationResolver = Substitute.For<IStationResolver>();
        }

        public void Dispose()
        {
            AppServices.Reset();
            ServiceLocator.ApplicationPaths = _originalPaths;
            ServiceLocator.TraceService = _originalTrace;
            ServiceLocator.NameResolver = _originalNames;
            ServiceLocator.StationResolver = _originalStations;
            Directory.Delete(_tempDir, recursive: true);
        }

        private ListSortStore CreateStore() => new(() => _ui, () => _saveCount++);

        private WalletTransactionsListViewModel CreateTransactions()
            => new(new EventAggregator(), dispatcher: null, CreateStore());

        private static CCPCharacter CreateCharacterWithTransactions()
        {
            var character = new CCPCharacter(new CharacterIdentity(1L, "Test Pilot"), new NullCharacterServices());
            character.WalletTransactions.Import(new[]
            {
                Transaction(1, day: 2, price: 30m),
                Transaction(2, day: 3, price: 10m),
                Transaction(3, day: 1, price: 20m),
            });
            return character;
        }

        private static SerializableWalletTransactionsListItem Transaction(long id, int day, decimal price) => new()
        {
            ID = id,
            TransactionDate = new DateTime(2026, 12, day, 0, 0, 0, DateTimeKind.Utc),
            Price = price,
            Quantity = 1,
            TypeName = "Item " + id,
            TransactionType = "buy",
            TransactionFor = "personal"
        };

        [Fact]
        public void Transactions_NothingSaved_ShowsNewestFirst()
        {
            using var vm = CreateTransactions();
            vm.Character = CreateCharacterWithTransactions();

            vm.Items.Select(t => t.ID).Should().Equal(2, 1, 3);
            _saveCount.Should().Be(0, "showing the default is not a choice to remember");
        }

        [Fact]
        public async Task Transactions_ChosenSort_SurvivesRestart()
        {
            using (var vm = CreateTransactions())
                vm.ToggleSort(WalletTransactionColumn.Price);
            _saveCount.Should().Be(1);

            // Write the real settings files, then read them back as a new session would
            await SettingsFileManager.SaveFromSerializableSettingsAsync(new SerializableSettings { UI = _ui });
            var loaded = await SettingsFileManager.LoadToSerializableSettingsAsync();
            loaded!.UI.Should().NotBeSameAs(_ui);
            _ui = loaded.UI;

            using var reopened = CreateTransactions();
            reopened.Character = CreateCharacterWithTransactions();
            reopened.SortColumn.Should().Be(WalletTransactionColumn.Price);
            reopened.SortAscending.Should().BeTrue();
            reopened.Items.Select(t => t.ID).Should().Equal(2, 3, 1);
        }

        [Fact]
        public void Transactions_ReversedDirection_IsRemembered()
        {
            using (var vm = CreateTransactions())
                vm.ToggleSort(WalletTransactionColumn.Date);

            using var reopened = CreateTransactions();
            reopened.SortColumn.Should().Be(WalletTransactionColumn.Date);
            reopened.SortAscending.Should().BeTrue();
        }

        [Fact]
        public void Transactions_InTheApp_ReadsAndSavesApplicationSettings()
        {
            var original = EveLens.Common.Settings.UI.ListSorts;
            var provider = Substitute.For<ISettingsProvider>();
            AppServices.SetSettings(provider);
            EveLens.Common.Settings.UI.ListSorts = new();
            try
            {
                using (var vm = new WalletTransactionsListViewModel())
                    vm.ToggleSort(WalletTransactionColumn.Quantity);
                provider.Received(1).Save();

                using var reopened = new WalletTransactionsListViewModel();
                reopened.SortColumn.Should().Be(WalletTransactionColumn.Quantity);
            }
            finally
            {
                EveLens.Common.Settings.UI.ListSorts = original;
            }
        }

        [Theory]
        [InlineData("{}")]
        [InlineData("{\"ListSorts\":null}")]
        [InlineData("{\"ListSorts\":{\"WalletTransactions\":null}}")]
        [InlineData("{\"ListSorts\":{\"WalletTransactions\":{\"Column\":null,\"Ascending\":true}}}")]
        [InlineData("{\"ListSorts\":{\"WalletTransactions\":{\"Column\":\"NoSuchColumn\",\"Ascending\":true}}}")]
        [InlineData("{\"ListSorts\":{\"WalletTransactions\":{\"Column\":\"999\",\"Ascending\":true}}}")]
        public void Transactions_MissingOrBadSavedSort_UsesDefaultAndCanSaveAgain(string json)
        {
            _ui = JsonSerializer.Deserialize<UISettings>(json, SettingsFileManager.DirectJsonOptions)!;

            using var vm = CreateTransactions();
            vm.SortColumn.Should().Be(WalletTransactionColumn.Date);
            vm.SortAscending.Should().BeFalse();

            vm.ToggleSort(WalletTransactionColumn.Client);
            _ui.ListSorts[TransactionsKey].Column.Should().Be(nameof(WalletTransactionColumn.Client));
        }

        [Fact]
        public void OtherLists_DoNotRememberTheirSort()
        {
            var original = EveLens.Common.Settings.UI.ListSorts;
            var provider = Substitute.For<ISettingsProvider>();
            AppServices.SetSettings(provider);
            EveLens.Common.Settings.UI.ListSorts = new();
            try
            {
                using (var vm = new WalletJournalListViewModel())
                    vm.SortAscending = !vm.SortAscending;

                provider.DidNotReceive().Save();
                EveLens.Common.Settings.UI.ListSorts.Should().BeEmpty();
            }
            finally
            {
                EveLens.Common.Settings.UI.ListSorts = original;
            }
        }
    }
}
