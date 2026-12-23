using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace RestockLowSelfTest
{
    /// <summary>
    /// Throwaway test plugin, never shipped. Loads the autosave, then copies the
    /// restock screen the way Enhanced Prefab Loader's ShopService does (copy the
    /// GameObject, swap the RestockItemScreen for a subclass that lists its own
    /// items) and presses Kitsune Shopkeeper's Restock Low button on each screen.
    /// Nothing is checked out and every save call is blocked.
    /// </summary>
    [BepInPlugin("local.selftest.restocklow", "Restock Low Self Test", "0.0.1")]
    public class SelfTest : BaseUnityPlugin
    {
        private static string _log;
        private static bool _started;

        private void Awake()
        {
            _log = Path.Combine(Path.GetDirectoryName(Info.Location), "RestockLowSelfTest.log");
            File.WriteAllText(_log, "");
            Application.runInBackground = true;

            var h = new Harmony("local.selftest.restocklow");
            var block = new HarmonyMethod(typeof(SelfTest), nameof(Block));
            foreach (var name in new[] { "Save", "SaveSetting", "AutoSaveMoveToEmptySaveSlot", "Delete", "DeleteBackup", "DeleteCloudFile" })
            {
                var m = AccessTools.Method(typeof(CSaveLoad), name);
                if (m != null) h.Patch(m, prefix: block);
                Log("save block " + name + ": " + (m != null));
            }
            h.Patch(AccessTools.Method(typeof(TitleScreen), "Start"), postfix: new HarmonyMethod(typeof(SelfTest), nameof(AfterTitle)));
            h.Patch(AccessTools.Method(typeof(RestockItemScreen), "Awake"), postfix: new HarmonyMethod(typeof(SelfTest), nameof(AfterScreenAwake)));
            Log("self test loaded");
        }

        public static bool Block(MethodBase __originalMethod)
        {
            Log("BLOCKED CSaveLoad." + __originalMethod.Name);
            return false;
        }

        public static void AfterTitle(TitleScreen __instance)
        {
            Log("title screen up, autosave present: " + CSaveLoad.HasSaveFile(0));
            if (CSaveLoad.HasSaveFile(0)) __instance.StartCoroutine(LoadSoon(__instance));
        }

        private static IEnumerator LoadSoon(TitleScreen title)
        {
            yield return new WaitForSecondsRealtime(4f);
            Log("pressing Continue");
            title.OnPressLoadGame();
        }

        public static void AfterScreenAwake(RestockItemScreen __instance)
        {
            if (_started || __instance.GetType() != typeof(RestockItemScreen)) return;
            _started = true;
            Log("restock screen awake at " + PathOf(__instance.transform));
            __instance.StartCoroutine(Run(__instance));
        }

        // ------------------------------------------------------------------ run

        private static IEnumerator Run(RestockItemScreen screen)
        {
            float until = Time.realtimeSinceStartup + 90f;
            while (Object.FindObjectOfType<ShelfManager>() == null && Time.realtimeSinceStartup < until)
                yield return new WaitForSecondsRealtime(1f);
            yield return new WaitForSecondsRealtime(20f);

            var needs = new Dictionary<(EItemType, bool), int>();
            Step("racks", () =>
            {
                var racks = RestockManager.GetWarehouseCompartmentList();
                int labelled = 0;
                foreach (var rack in racks)
                {
                    if (rack == null || rack.GetItemType() == EItemType.None) continue;
                    labelled++;
                    var key = (rack.GetItemType(), rack.GetIsBigBox());
                    needs.TryGetValue(key, out int sum);
                    needs[key] = sum + Mathf.Max(0, rack.GetMaxBoxCount(key.Item2) - rack.GetItemCount());
                }
                Log($"racks: {racks.Count} compartments, {labelled} labelled, {needs.Count} item+size kinds, " +
                    $"{needs.Count(n => n.Value > 0)} with empty slots, {needs.Values.Sum()} empty slots in all");
                Log("restock list entries (plugin's own view): " + List().Count);

                var loose = new Dictionary<(EItemType, bool), int>();
                foreach (var box in CSingleton<RestockManager>.Instance.m_ItemPackagingBoxList)
                {
                    if (box == null || box.m_IsStored || box.m_ItemCompartment == null || box.m_ItemCompartment.GetItemCount() <= 0) continue;
                    var k = (box.GetItemType(), box.m_IsBigBox);
                    loose.TryGetValue(k, out int n);
                    loose[k] = n + 1;
                }
                var so0 = CSingleton<InventoryBase>.Instance.m_StockItemData_SO;
                foreach (var need in needs.Where(n => n.Value > 0).OrderBy(n => (int)n.Key.Item1))
                {
                    loose.TryGetValue(need.Key, out int l);
                    var idx = InventoryBase.GetRestockDataIndexList(need.Key.Item1).Where(i => List()[i].isBigBox == need.Key.Item2).ToList();
                    bool shown = so0.m_ShownItemType.Contains(need.Key.Item1) || so0.m_ShownAccessoryItemType.Contains(need.Key.Item1) || so0.m_ShownFigurineItemType.Contains(need.Key.Item1);
                    Log($"  need {need.Key.Item1}{(need.Key.Item2 ? "/big" : "")}: {need.Value} empty, {l} loose, main app sells it {shown}, " +
                        $"board app {so0.m_ShownBoardGameItemType.Contains(need.Key.Item1)}, entries [{string.Join(",", idx)}], unlocked [{string.Join(",", idx.Select(i => CPlayerData.GetIsItemLicenseUnlocked(i)))}]");
                }
                Log("pending box orders: " + CPlayerData.m_SpawnBoxRestockIndexWaitingList.Count);
            });

            // A: the game's own app.
            Step("A open", () => screen.OpenScreen());
            yield return null;
            Dictionary<int, int> cartA = null;
            Step("A press", () =>
            {
                Log("A button: " + Describe(FindButton(screen)));
                Press(screen);
                cartA = Cart(screen);
                Log("A cart after 1 press: " + Show(cartA));
                Press(screen);
                Log("A cart after 2 presses: " + Show(Cart(screen)) + (Same(cartA, Cart(screen)) ? "  SAME" : "  CHANGED"));
                Clear(screen);
                screen.CloseScreen();
            });
            yield return null;

            // What the two stand-in shops sell: every other entry the game's app
            // would have ordered, plus a few it would not, over two pages.
            var so = CSingleton<InventoryBase>.Instance.m_StockItemData_SO;
            var wanted = (cartA ?? new Dictionary<int, int>()).Keys.OrderBy(k => k).ToList();
            var page0 = new List<RestockData>();
            var page1 = new List<RestockData>();
            for (int i = 0; i < wanted.Count; i += 2) (i % 4 == 0 ? page0 : page1).Add(List()[wanted[i]]);
            foreach (var t in so.m_ShownFigurineItemType.Take(2))
                foreach (int i in InventoryBase.GetRestockDataIndexList(t)) page1.Add(List()[i]);
            foreach (var t in so.m_ShownAccessoryItemType.Take(2))
                foreach (int i in InventoryBase.GetRestockDataIndexList(t)) page0.Add(List()[i]);
            page0 = page0.Distinct().ToList();
            page1 = page1.Distinct().Where(d => !page0.Contains(d)).ToList();
            var pages = new List<List<RestockData>> { page0, page1, new List<RestockData>(), page0.Concat(page1).ToList() };
            Log("shop page 0 sells: " + string.Join(",", page0.Select(d => List().IndexOf(d))));
            Log("shop page 1 sells: " + string.Join(",", page1.Select(d => List().IndexOf(d))));

            // B: a copy whose button was copied with it (the game's app already has one).
            PagedShop paged = null;
            Step("B build", () => paged = Build<PagedShop>(screen, "SelfTest_Paged_Grp", pages, dropButton: false));
            yield return null;
            yield return null;
            Step("B open", () => paged.OpenScreen());
            yield return null;
            Step("B press", () =>
            {
                Log("B button: " + Describe(FindButton(paged)));
                Press(paged);
                Log("B cart (copied button, shop with pages): " + Show(Cart(paged)));
                Log("B game app's cart: " + Show(Cart(screen)));
                Clear(paged);
                Clear(screen);
                paged.CloseScreen();
            });
            yield return null;

            // C: a copy with no button yet, and no list of pages to read.
            PlainShop plain = null;
            Step("C build", () => plain = Build<PlainShop>(screen, "SelfTest_Plain_Grp", pages, dropButton: true));
            yield return null;
            yield return null;
            Step("C open", () => plain.OpenScreen());
            yield return null;
            Step("C press", () =>
            {
                Log("C button: " + Describe(FindButton(plain)));
                Press(plain);
                Log("C cart (new button, open page only): " + Show(Cart(plain)));
                Log("C game app's cart: " + Show(Cart(screen)));
                Clear(plain);
                Clear(screen);
                plain.CloseScreen();
            });
            yield return null;

            Log("DONE");
            yield return new WaitForSecondsRealtime(2f);
            Application.Quit();
        }

        private static T Build<T>(RestockItemScreen source, string name, List<List<RestockData>> pages, bool dropButton) where T : MimicShop
        {
            var go = Object.Instantiate(source.gameObject, source.transform.parent);
            go.name = name;
            var old = go.GetComponent<RestockItemScreen>();
            Log(name + ": copied, button came with the copy: " + (FindButton(old) != null));
            if (dropButton && FindButton(old) != null) Object.DestroyImmediate(FindButton(old).gameObject);

            go.SetActive(false);
            var shop = go.AddComponent<T>();
            for (var t = typeof(RestockItemScreen); t != null && t != typeof(MonoBehaviour); t = t.BaseType)
                foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    f.SetValue(shop, f.GetValue(old));
            Object.DestroyImmediate(old);
            shop.SetPages(pages);
            go.SetActive(true);
            return shop;
        }

        // -------------------------------------------------------------- helpers

        private static List<RestockData> List() => CSingleton<InventoryBase>.Instance.m_StockItemData_SO.m_RestockDataList;

        private static Transform FindButton(Component under) => FindDeep(under.transform, "KitsuneRestockLowBtn");

        private static void Press(RestockItemScreen screen)
        {
            var b = FindButton(screen);
            if (b == null) { Log("  no button to press"); return; }

            // A save with a loose box on the floor for every empty rack slot has
            // nothing low. For the length of the press only, in memory, loose
            // boxes are marked as racked, so every empty slot counts.
            var hidden = new List<InteractablePackagingBox_Item>();
            foreach (var box in CSingleton<RestockManager>.Instance.m_ItemPackagingBoxList)
                if (box != null && !box.m_IsStored) { box.m_IsStored = true; hidden.Add(box); }
            try
            {
                foreach (var button in b.GetComponentsInChildren<Button>(true)) button.onClick.Invoke();
            }
            finally
            {
                foreach (var box in hidden) box.m_IsStored = false;
            }
        }

        private static string Describe(Transform b)
        {
            if (b == null) return "MISSING";
            var label = b.GetComponentInChildren<TMPro.TextMeshProUGUI>(true);
            return $"present, active {b.gameObject.activeInHierarchy}, label '{(label != null ? label.text : "?")}', " +
                   $"components {string.Join("+", b.GetComponents<MonoBehaviour>().Select(m => m.GetType().Name))}";
        }

        private static Dictionary<int, int> Cart(RestockItemScreen screen)
        {
            var f = AccessTools.Field(typeof(RestockItemScreen), "m_CartItemList");
            return new Dictionary<int, int>((Dictionary<int, int>)f.GetValue(screen));
        }

        private static void Clear(RestockItemScreen screen)
        {
            foreach (var kv in Cart(screen)) screen.RemoveFromCartForCheckout(kv.Key, kv.Value);
        }

        private static bool Same(Dictionary<int, int> a, Dictionary<int, int> b) =>
            a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out int v) && v == kv.Value);

        private static string Show(Dictionary<int, int> cart)
        {
            if (cart.Count == 0) return "(empty)";
            return cart.Count + " lines, " + cart.Values.Sum() + " boxes: " +
                   string.Join(" ", cart.OrderBy(kv => kv.Key).Select(kv => $"[{kv.Key} {List()[kv.Key].itemType}{(List()[kv.Key].isBigBox ? "/big" : "")} x{kv.Value}]"));
        }

        private static void Step(string name, Action body)
        {
            try { body(); }
            catch (Exception ex) { Log("STEP " + name + " THREW: " + ex); }
        }

        internal static void Log(string line)
        {
            try { File.AppendAllText(_log, DateTime.Now.ToString("HH:mm:ss.fff") + "  " + line + Environment.NewLine); }
            catch { }
        }

        private static string PathOf(Transform t)
        {
            var path = t.name;
            for (var p = t.parent; p != null; p = p.parent) path = p.name + "/" + path;
            return path;
        }

        internal static Transform FindDeep(Transform root, string name)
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
    /// A shop screen that lists its own items, as the loader's shared shop screen
    /// does: its wake resets the click of the buttons it knows, and its page
    /// fill ignores the game's shown lists.
    /// </summary>
    public abstract class MimicShop : RestockItemScreen
    {
        protected abstract List<List<RestockData>> Pages { get; }
        public abstract void SetPages(List<List<RestockData>> pages);
        private int currentPageIndex;

        protected override void Awake()
        {
            var bar = SelfTest.FindDeep(transform, "WebsiteTopBar");
            foreach (var n in new[] { "PackBtn", "AccessoriesBtn", "FigurineBtn", "AllBtn", "SortBtn", "CheckoutBtn" })
            {
                var b = bar != null ? bar.Find(n) : null;
                var button = b != null ? b.GetComponent<Button>() : null;
                if (button != null) button.onClick = new Button.ButtonClickedEvent();
            }
            base.Awake();
        }

        protected override void EvaluateRestockItemPanelUI(int _)
        {
            if (Pages == null || Pages.Count == 0) return;
            var all = CSingleton<InventoryBase>.Instance.m_StockItemData_SO.m_RestockDataList;
            var items = Pages[currentPageIndex];
            for (int i = 0; i < m_RestockItemPanelUIList.Count; i++)
            {
                if (i < items.Count)
                {
                    m_RestockItemPanelUIList[i].Init(this, all.IndexOf(items[i]));
                    m_RestockItemPanelUIList[i].SetActive(true);
                    m_ScrollEndPosParent = m_RestockItemPanelUIList[i].gameObject;
                }
                else
                {
                    m_RestockItemPanelUIList[i].SetActive(false);
                }
            }
        }
    }

    public class PagedShop : MimicShop
    {
        private List<List<RestockData>> pageItems = new List<List<RestockData>>();
        protected override List<List<RestockData>> Pages => pageItems;
        public override void SetPages(List<List<RestockData>> pages) => pageItems = pages;
    }

    public class PlainShop : MimicShop
    {
        private List<List<RestockData>> shelves = new List<List<RestockData>>();
        protected override List<List<RestockData>> Pages => shelves;
        public override void SetPages(List<List<RestockData>> pages) => shelves = pages;
    }
}
