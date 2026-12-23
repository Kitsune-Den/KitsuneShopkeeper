using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace KitsunePricer
{
    /// <summary>
    /// A "Restock Low" button in the restock app that fills the game's own cart
    /// with boxes for every item running low. Checkout is left to the player.
    ///
    /// Low is measured in warehouse rack slots, counted in boxes. Each warehouse
    /// compartment labelled with an item holds so many boxes of its size; every
    /// empty slot is one box to order, however full or empty the boxes already
    /// racked there are. A rack for 4 boxes holding 1 orders 3.
    ///
    /// Boxes already out in the shop count against the empty slots, since they
    /// are on their way to the rack: boxes on the floor, in the player's or a
    /// stocker's hands, and paid for but still waiting to spawn. So do boxes in
    /// the cart, so pressing twice adds nothing the second time. Empty boxes are
    /// not counted. Slots are counted per box size, as a rack compartment takes
    /// one size at a time, and only that size is bought for it; if that size is
    /// not unlocked the slots are left alone.
    ///
    /// Only items with a labelled warehouse compartment are considered. The game
    /// keeps a label when its compartment empties (CGameManager turns
    /// m_LockItemLabel on at startup and nothing turns it off), so a label only
    /// goes when the player right-clicks it away, and the item drops out of the
    /// fill with it.
    ///
    /// Boxes go in through RestockItemScreen.AddToCartForCheckout, the call the
    /// card's own add-to-cart dialog makes, so the cart total, badge and checkout
    /// all behave as if they had been added by hand. Each app only fills the items
    /// it sells: the board game app its board games, the main app the rest, and
    /// a shop app another mod adds the items on its own pages.
    /// </summary>
    internal static class RestockFiller
    {
        private const string ButtonName = "KitsuneRestockLowBtn";
        internal const string Caption = "Restock Low";

        /// <summary>Harmony postfix on RestockItemScreen.Init. Also runs for the board game app.</summary>
        public static void AfterInit(RestockItemScreen __instance)
        {
            try
            {
                var bar = FindDeep(__instance.transform, "WebsiteTopBar");
                if (bar == null) return;

                var existing = bar.Find(ButtonName);
                bool show = Plugin.Ready && Plugin.RestockLowButton.Value;
                if (existing != null)
                {
                    existing.gameObject.SetActive(show);
                    return;
                }
                if (show) CreateButton(__instance, bar);
            }
            catch (Exception ex)
            {
                Plugin.DiagOnce("hook-restockscreen", "restock low button threw (suppressed): " + ex);
            }
        }

        // ---------------------------------------------------------------- filling

        internal static void OnPress(RestockLowClick button, TextMeshProUGUI label)
        {
            // The screen is looked up at press time, from wherever this button
            // is now, so a copy of the app made by another mod fills its own
            // screen and not the one the button was first made on.
            var screen = button.GetComponentInParent<RestockItemScreen>(true);

            string result;
            if (screen == null)
            {
                result = "Not here";
                Plugin.DiagOnce("restock-no-screen", "restock low: pressed outside a restock app, at " + PathOf(button.transform));
            }
            else
            {
                try
                {
                    result = FillCart(screen);
                }
                catch (Exception ex)
                {
                    result = "Failed";
                    Plugin.DiagOnce("restock-fill", "restock low fill threw: " + ex);
                }
                if (Plugin.DebugLogging.Value)
                    Plugin.Diag($"restock low: pressed on {screen.GetType().Name} at {PathOf(screen.transform)}: {result}");
            }

            // On the button itself: it was just clicked, so it is active, which
            // a screen another mod copied may not be.
            if (label != null) button.StartCoroutine(Flash(label, result));

            // A clicked Button stays selected, and so tinted, until something else
            // is clicked. The game's tabs don't linger like that; neither should this.
            if (UnityEngine.EventSystems.EventSystem.current != null)
                UnityEngine.EventSystems.EventSystem.current.SetSelectedGameObject(null);
        }

        private static string FillCart(RestockItemScreen screen)
        {
            if (!Plugin.Ready || !GameScene.Ready) return "Not ready";

            var sold = SoldHere(screen);
            if (sold.Count == 0) return "No items";
            var slots = EmptyRackSlots();
            if (slots.Count == 0) return "No racks";
            var loose = LooseBoxes();

            var done = new HashSet<(EItemType, bool)>();
            int added = 0;
            bool full = false;

            // In restock list order, so the cart reads like the app does.
            foreach (var entry in sold)
            {
                var key = (entry.data.itemType, entry.data.isBigBox);
                if (!done.Add(key)) continue;
                if (!slots.TryGetValue(key, out int empty)) continue;

                loose.TryGetValue(key, out int outInShop);
                int boxes = empty - outInShop - InCart(screen, sold, key);
                if (boxes <= 0) continue;

                int index = PickBox(sold, key);
                if (index < 0) continue;

                // A new cart line needs a free checkout row, or the checkout
                // screen indexes past its list.
                if ((screen.GetBoxCountInCart(index) == 0 && !screen.HasEnoughCartSlot()) ||
                    !screen.CanAddToCart(boxes))
                {
                    full = true;
                    continue;
                }

                screen.AddToCartForCheckout(index, boxes);
                added += boxes;
                if (Plugin.DebugLogging.Value)
                    Plugin.Diag($"restock low: {key.Item1} {(key.Item2 ? "big" : "small")} boxes, " +
                                $"{empty} empty slots, {outInShop} loose, +{boxes}");
            }

            if (added > 0) return "+" + added + (added == 1 ? " box" : " boxes") + (full ? ", cart full" : "");
            return full ? "Cart full" : "Nothing low";
        }

        /// <summary>
        /// Empty box slots per item and box size over every labelled warehouse
        /// compartment. Item count on a rack compartment is its box count.
        /// </summary>
        private static Dictionary<(EItemType, bool), int> EmptyRackSlots()
        {
            var slots = new Dictionary<(EItemType, bool), int>();
            var racks = RestockManager.GetWarehouseCompartmentList();
            if (racks == null) return slots;

            for (int i = 0; i < racks.Count; i++)
            {
                var rack = racks[i];
                if (rack == null) continue;

                var itemType = rack.GetItemType();
                if (itemType == EItemType.None) continue;

                bool bigBox = rack.GetIsBigBox();
                var key = (itemType, bigBox);
                slots.TryGetValue(key, out int sum);
                slots[key] = sum + Mathf.Max(0, rack.GetMaxBoxCount(bigBox) - rack.GetItemCount());
            }
            return slots;
        }

        /// <summary>
        /// Boxes with stock in them that are not on a rack yet, per item and box
        /// size: on the floor, being carried, or paid for and waiting to spawn.
        /// </summary>
        private static Dictionary<(EItemType, bool), int> LooseBoxes()
        {
            var loose = new Dictionary<(EItemType, bool), int>();

            void Add(EItemType itemType, bool bigBox, int boxes)
            {
                if (itemType == EItemType.None || boxes <= 0) return;
                loose.TryGetValue((itemType, bigBox), out int sum);
                loose[(itemType, bigBox)] = sum + boxes;
            }

            var boxList = CSingleton<RestockManager>.Instance.m_ItemPackagingBoxList;
            if (boxList != null)
            {
                for (int i = 0; i < boxList.Count; i++)
                {
                    var box = boxList[i];
                    if (box == null || box.m_IsStored || box.m_ItemCompartment == null) continue;
                    if (box.m_ItemCompartment.GetItemCount() > 0) Add(box.GetItemType(), box.m_IsBigBox, 1);
                }
            }

            var pendingIndex = CPlayerData.m_SpawnBoxRestockIndexWaitingList;
            var pendingBoxes = CPlayerData.m_SpawnBoxItemCountWaitingList;
            for (int i = 0; i < pendingIndex.Count && i < pendingBoxes.Count; i++)
            {
                var d = InventoryBase.GetRestockData(pendingIndex[i]);
                Add(d.itemType, d.isBigBox, pendingBoxes[i]);
            }
            return loose;
        }

        // ------------------------------------------------------- what an app sells

        /// <summary>
        /// The restock entries the pressed app sells, lowest index first.
        ///
        /// The game's two apps fill their pages from the game's shown lists. A
        /// shop app another mod adds fills its pages itself, from items the
        /// shown lists never hold, so it is asked what it shows instead.
        ///
        /// Entries are always read through the game's own methods, never from
        /// m_RestockDataList directly. Enhanced Prefab Loader keeps the items of
        /// its content mods outside that list and rewrites the game's code to
        /// see them after its end; a plugin's own read of the list stops at the
        /// last base game item.
        /// </summary>
        private static List<(int index, RestockData data)> SoldHere(RestockItemScreen screen)
        {
            List<int> indexes;
            string source;

            var filledBy = PageFillerOf(screen);
            if (filledBy == typeof(RestockItemBoardGameScreen))
            {
                indexes = ShownIndexes(boardGames: true);
                source = "the game's board game list";
            }
            else if (filledBy == null || filledBy == typeof(RestockItemScreen))
            {
                indexes = ShownIndexes(boardGames: false);
                source = "the game's shown lists";
            }
            else
            {
                indexes = PagedIndexes(screen);
                source = "its own pages";
                if (indexes == null)
                {
                    indexes = PanelIndexes(screen);
                    source = "its open page";
                }
            }

            indexes.Sort();
            var sold = new List<(int, RestockData)>();
            foreach (int index in indexes)
            {
                var data = Entry(index);
                if (data != null && data.itemType != EItemType.None) sold.Add((index, data));
            }

            if (Plugin.DebugLogging.Value)
                Plugin.Diag($"restock low: {screen.GetType().Name} sells {sold.Count} entries, from {source}" +
                            (sold.Count > 0 ? $" (index {sold[0].Item1} to {sold[sold.Count - 1].Item1})" : ""));
            return sold;
        }

        /// <summary>
        /// The class whose code fills this screen's pages: the game's for its own
        /// two apps and for any copy that only restyles them, another mod's when
        /// the screen lists its own items.
        /// </summary>
        private static Type PageFillerOf(RestockItemScreen screen)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            try
            {
                return screen.GetType().GetMethod("EvaluateRestockItemPanelUI", flags, null, new[] { typeof(int) }, null)?.DeclaringType;
            }
            catch (AmbiguousMatchException)
            {
                return null;
            }
        }

        private static List<int> ShownIndexes(bool boardGames)
        {
            var so = CSingleton<InventoryBase>.Instance.m_StockItemData_SO;
            var shown = new HashSet<EItemType>();
            if (boardGames)
            {
                shown.UnionWith(so.m_ShownBoardGameItemType);
            }
            else
            {
                shown.UnionWith(so.m_ShownItemType);
                shown.UnionWith(so.m_ShownAccessoryItemType);
                shown.UnionWith(so.m_ShownFigurineItemType);
            }
            shown.Remove(EItemType.None);

            var indexes = new List<int>();
            foreach (var itemType in shown)
                indexes.AddRange(InventoryBase.GetRestockDataIndexList(itemType));
            return indexes;
        }

        /// <summary>
        /// Every item of the shop open on Enhanced Prefab Loader's shop screen.
        /// That one screen serves all the shop apps its content mods add, and
        /// keeps the open shop's items in a private list of pages (packs,
        /// accessories, figurines, all). Read by name, so that all pages count
        /// and not only the open one. Null if the screen keeps no such list, or
        /// keeps it some other way: the open page is used then.
        /// </summary>
        private static List<int> PagedIndexes(RestockItemScreen screen)
        {
            try
            {
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
                FieldInfo field = null;
                for (var t = screen.GetType(); t != null && t != typeof(RestockItemScreen) && field == null; t = t.BaseType)
                    field = t.GetField("pageItems", flags);
                if (field == null || !(field.GetValue(screen) is IEnumerable pages)) return null;

                var entries = new List<RestockData>();
                foreach (var page in pages)
                {
                    if (!(page is IEnumerable<RestockData> items)) continue;
                    foreach (var item in items)
                        if (item != null && !entries.Contains(item)) entries.Add(item);
                }

                // An entry's index is found the way the game finds it, by item.
                var indexes = new List<int>();
                foreach (var entry in entries)
                    foreach (int index in InventoryBase.GetRestockDataIndexList(entry.itemType))
                        if (ReferenceEquals(Entry(index), entry) && !indexes.Contains(index)) indexes.Add(index);

                return indexes.Count > 0 ? indexes : null;
            }
            catch (Exception ex)
            {
                Plugin.DiagOnce("restock-pages", "restock low: could not read the shop's pages, using its open page: " + ex);
                return null;
            }
        }

        /// <summary>The entries on the cards the screen is showing now: its open page.</summary>
        private static List<int> PanelIndexes(RestockItemScreen screen)
        {
            var indexes = new List<int>();
            var panels = screen.m_RestockItemPanelUIList;
            if (panels == null) return indexes;

            foreach (var panel in panels)
            {
                if (panel == null || !panel.IsActive()) continue;
                int index = (int)panel.GetIndex();
                if (index >= 0 && !indexes.Contains(index)) indexes.Add(index);
            }
            return indexes;
        }

        /// <summary>A restock entry by index, or null if the game has none there.</summary>
        private static RestockData Entry(int index)
        {
            if (index < 0) return null;
            try
            {
                return InventoryBase.GetRestockData(index);
            }
            catch (ArgumentOutOfRangeException)
            {
                return null;
            }
        }

        /// <summary>Boxes of this item and size already in the cart.</summary>
        private static int InCart(RestockItemScreen screen, List<(int index, RestockData data)> sold, (EItemType, bool) key)
        {
            int boxes = 0;
            foreach (var entry in sold)
                if (entry.data.itemType == key.Item1 && entry.data.isBigBox == key.Item2)
                    boxes += Mathf.Max(0, screen.GetBoxCountInCart(entry.index));
            return boxes;
        }

        /// <summary>
        /// The restock entry to buy from: this item in this box size, unlocked and
        /// not hidden by the prologue. -1 if it cannot be bought yet.
        /// </summary>
        private static int PickBox(List<(int index, RestockData data)> sold, (EItemType, bool) key)
        {
            bool prologue = CSingleton<CGameManager>.Instance.m_IsPrologue;
            foreach (var entry in sold)
            {
                if (entry.data.itemType != key.Item1 || entry.data.isBigBox != key.Item2) continue;
                if (prologue && !entry.data.prologueShow) continue;
                if (CPlayerData.GetIsItemLicenseUnlocked(entry.index)) return entry.index;
            }
            return -1;
        }

        private static IEnumerator Flash(TextMeshProUGUI label, string message)
        {
            label.text = message;
            yield return new WaitForSecondsRealtime(2f);
            if (label != null) label.text = Caption;
        }

        // ----------------------------------------------------------------- button

        /// <summary>
        /// A copy of the app's own Sort button, so it matches the bar. The copy is
        /// made while the source is inactive and only switched on once cleaned up:
        /// the label's localisation component would otherwise put "Sort" back, and
        /// the copied click and controller events would open the sort screen.
        ///
        /// The board game app's bar has no Sort button. It does carry the main
        /// app's category tabs, switched off, so the Booster Packs tab is copied
        /// there instead.
        /// </summary>
        private static void CreateButton(RestockItemScreen screen, Transform bar)
        {
            var sort = (bar.Find("SortBtn") ?? bar.Find("PackBtn")) as RectTransform;
            if (sort == null)
            {
                Plugin.DiagOnce("restock-button-template", "restock low button: no button in the top bar to copy");
                return;
            }

            GameObject go;
            bool wasActive = sort.gameObject.activeSelf;
            sort.gameObject.SetActive(false);
            try
            {
                go = Object.Instantiate(sort.gameObject, bar, false);
            }
            finally
            {
                sort.gameObject.SetActive(wasActive);
            }
            go.name = ButtonName;

            foreach (var mb in go.GetComponentsInChildren<MonoBehaviour>(true))
                if (mb != null && mb.GetType().Name == "Localize") Object.DestroyImmediate(mb);

            var label = go.GetComponentInChildren<TextMeshProUGUI>(true);
            if (label == null)
            {
                Object.Destroy(go);
                Plugin.DiagOnce("restock-button-text", "restock low button: Sort button has no text to relabel");
                return;
            }
            label.text = Caption;
            label.textWrappingMode = TextWrappingModes.NoWrap;
            label.fontSizeMax = label.fontSize;
            label.fontSizeMin = label.fontSize * 0.5f;
            label.enableAutoSizing = true;

            foreach (var cb in go.GetComponentsInChildren<ControllerButton>(true))
            {
                cb.m_OnSelectedEvent = new UnityEvent();
                cb.m_OnDeselectedEvent = new UnityEvent();
                cb.m_OnPressLeftEvent = new UnityEvent();
                cb.m_OnPressRightEvent = new UnityEvent();
            }

            // Click handlers added in code are not copied when a GameObject is
            // copied, so a button wired here went dead in any copy of the app
            // another mod made (PokeShop in QOL ShopOS). The component is
            // copied with the button and wires each copy up for itself.
            foreach (var button in go.GetComponentsInChildren<Button>(true))
                button.onClick = new Button.ButtonClickedEvent();
            go.AddComponent<RestockLowClick>();

            Place((RectTransform)go.transform, sort, bar);
            go.SetActive(true);
        }

        /// <summary>
        /// Makes room in the top bar and puts the button after the last tab.
        ///
        /// The bar has no free slot: the tabs run from the logo almost to the cart
        /// total. So the tabs are packed left against the logo with a tighter gap,
        /// and the button takes the space that frees.
        ///
        /// Rects here are not what is drawn. The cart total's white box is a child
        /// image that reaches about 70 units left of TotalPriceBG's own rect, and
        /// the tab sprites and logo carry a transparent margin. The clearance is
        /// measured on build 26358084 so the gap before the price matches the
        /// gaps between tabs.
        /// </summary>
        private static void Place(RectTransform button, RectTransform sort, Transform bar)
        {
            const float spacing = 12f;
            const float priceClearance = 95f;

            var cart = (bar.Find("TotalPriceBG") ?? bar.Find("CheckoutBtn")) as RectTransform;
            float right = cart != null ? Edge(cart, -1) - priceClearance : sort.anchoredPosition.x + 600f;

            var tabs = new List<RectTransform>();
            foreach (Transform child in bar)
            {
                if (child == button || child == cart || !child.gameObject.activeSelf) continue;
                if (!child.name.EndsWith("Btn") || child.name == "CheckoutBtn") continue;
                if (!(child is RectTransform r) || r.anchorMin != r.anchorMax) continue;
                if (r.anchoredPosition.x < right) tabs.Add(r);
            }
            tabs.Sort((a, b) => a.anchoredPosition.x.CompareTo(b.anchoredPosition.x));

            if (tabs.Count == 0)
            {
                PlaceBeforePrice(button, sort, bar, cart, right, spacing);
                return;
            }

            var logo = bar.Find("Logo") as RectTransform;
            float cursor = logo != null && logo.gameObject.activeSelf && logo.anchorMin == logo.anchorMax
                ? Edge(logo, 1)
                : tabs.Count > 0 ? Edge(tabs[0], -1) : right - sort.rect.width * sort.localScale.x;

            foreach (var tab in tabs)
            {
                float shift = Mathf.Min(0f, cursor - Edge(tab, -1));
                tab.anchoredPosition += new Vector2(shift, 0f);
                cursor = Edge(tab, 1) + spacing;
            }

            Fit(button, sort, cursor, right, alignRight: false);
        }

        /// <summary>
        /// For a bar with no tabs, such as the board game app's: the button sits
        /// against the price and keeps clear of whatever is to its left. The title
        /// there is a centred text in a box far wider than its words, so a text
        /// counts by the width of what it says rather than by its rect.
        /// </summary>
        private static void PlaceBeforePrice(RectTransform button, RectTransform template, Transform bar,
            RectTransform cart, float right, float spacing)
        {
            float left = float.MinValue;
            foreach (Transform child in bar)
            {
                if (child == button || child == cart || !child.gameObject.activeSelf) continue;
                if (!(child is RectTransform r) || r.anchorMin != r.anchorMax) continue;

                float l = Edge(r, -1), rr = Edge(r, 1);
                if (r.GetComponent<TextMeshProUGUI>() is TextMeshProUGUI text && text.text.Length > 0)
                {
                    float half = Mathf.Min(r.sizeDelta.x, text.preferredWidth) * r.localScale.x * 0.5f;
                    l = r.anchoredPosition.x - half;
                    rr = r.anchoredPosition.x + half;
                }

                if (l < right && rr > left) left = rr;
            }

            float cursor = left == float.MinValue ? right - template.rect.width * template.localScale.x : left + spacing;
            Fit(button, template, cursor, right, alignRight: true);
        }

        /// <summary>
        /// Sizes the button into [left, right]. It keeps the template's height and
        /// narrows to fit; only if that would leave it under half as wide does it
        /// shrink as a whole.
        /// </summary>
        private static void Fit(RectTransform button, RectTransform template, float left, float right, bool alignRight)
        {
            float gap = right - left;
            float scale = template.localScale.x;
            float width = Mathf.Min(template.rect.width, gap / scale);
            if (width < template.rect.width * 0.5f)
            {
                width = template.rect.width * 0.5f;
                scale = Mathf.Max(0.05f, gap / width);
            }

            float half = width * scale * 0.5f;
            button.localScale = new Vector3(scale, scale, 1f);
            button.sizeDelta = new Vector2(width, template.sizeDelta.y);
            button.anchoredPosition = new Vector2(alignRight ? right - half : left + half, template.anchoredPosition.y);
        }

        /// <summary>Left (-1) or right (1) edge of a centre-anchored rect in its parent's space.</summary>
        private static float Edge(RectTransform r, int side)
        {
            float width = r.sizeDelta.x * r.localScale.x;
            return side < 0
                ? r.anchoredPosition.x - width * r.pivot.x
                : r.anchoredPosition.x + width * (1f - r.pivot.x);
        }

        private static string PathOf(Transform t)
        {
            var path = t.name;
            for (var p = t.parent; p != null; p = p.parent) path = p.name + "/" + path;
            return path;
        }

        private static Transform FindDeep(Transform root, string name)
        {
            if (root.name == name) return root;
            for (int i = 0; i < root.childCount; i++)
            {
                var found = FindDeep(root.GetChild(i), name);
                if (found != null) return found;
            }
            return null;
        }
    }

    /// <summary>
    /// Sits on the Restock Low button and wires its click. Unity copies this
    /// component with the button but not a listener added in code, so every
    /// copy of the button wires itself here when it wakes.
    /// </summary>
    internal class RestockLowClick : MonoBehaviour
    {
        private void Awake()
        {
            // A copy made while the button was showing a result would keep it.
            var label = GetComponentInChildren<TextMeshProUGUI>(true);
            if (label != null) label.text = RestockFiller.Caption;

            foreach (var button in GetComponentsInChildren<Button>(true))
            {
                button.onClick = new Button.ButtonClickedEvent();
                button.onClick.AddListener(() => RestockFiller.OnPress(this, label));
            }
        }
    }
}
