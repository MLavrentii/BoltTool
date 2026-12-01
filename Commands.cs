using System;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using BoltToolApp.Cad;
using BoltToolApp.Data;
using BoltToolApp.UI;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: ExtensionApplication(typeof(BoltToolApp.Plugin))]
[assembly: CommandClass(typeof(BoltToolApp.Commands))]

namespace BoltToolApp
{
    public class Plugin : IExtensionApplication
    {
        public void Initialize()
        {
            try
            {
                LengthGripOverrule.Register();
                RibbonUi.Create();
                AcApp.DocumentManager.MdiActiveDocument?.Editor.WriteMessage(
                    "\nBolt Tool loaded. Commands: BOLTTOOL (window), BOLTEDIT (edit a bolt block), BOLTTORQUE (torque calculator).");
            }
            catch (System.Exception ex)
            {
                AcApp.DocumentManager.MdiActiveDocument?.Editor.WriteMessage("\nBolt Tool init error: " + ex.Message);
            }
        }

        public void Terminate() => LengthGripOverrule.Unregister();
    }

    public class Commands
    {
        static BoltToolWindow _window;

        /// <summary>Job + action handed over from the modeless window to a command context.</summary>
        internal static BoltJob PendingJob;
        internal static ObjectId PendingTarget = ObjectId.Null;
        static string _dynTried;   // block name the Block Editor script already ran for (no endless loop if it fails)

        /// <summary>
        /// Dynamic block option: creates the definition, and if it is not dynamic yet, queues the Block Editor script
        /// followed by <paramref name="continueCommand"/> (which then finds the dynamic definition). Returns true when
        /// the script was queued – the caller must stop and keep the pending job.
        /// </summary>
        static ObjectId _dynBtr = ObjectId.Null;   // block renamed to a temporary name for the Block Editor script
        static string _dynRealName;

        static string DynLogPath => System.IO.Path.Combine(Standards.DataFolder, "dynamic_log.txt");

        static void DynLog(string line)
        {
            try { System.IO.File.AppendAllText(DynLogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}{Environment.NewLine}"); } catch { }
        }

        /// <summary>Gives the block its real name back after the Block Editor script.</summary>
        static void RestoreDynName(Document doc)
        {
            if (_dynBtr.IsNull) return;
            try
            {
                if (!_dynBtr.IsErased && _dynBtr.Database == doc.Database)
                {
                    using var tr = doc.Database.TransactionManager.StartTransaction();
                    var btr = (BlockTableRecord)tr.GetObject(_dynBtr, OpenMode.ForWrite);
                    var bt = (BlockTable)tr.GetObject(doc.Database.BlockTableId, OpenMode.ForRead);
                    if (btr.Name != _dynRealName && !bt.Has(_dynRealName)) btr.Name = _dynRealName;
                    tr.Commit();
                }
            }
            catch (System.Exception ex) { DynLog("rename back failed: " + ex.Message); }
            _dynBtr = ObjectId.Null; _dynRealName = null;
        }

        /// <summary>
        /// Runs inside the Block Editor (started by the dynamic-block script): adds the linear parameter and the move
        /// action. The parameter and the nut-side objects are found here and passed to BACTIONTOOL as objects, so the
        /// user never has to pick anything. Then the nut-side objects go back to layer 0 / the wipeout layer.
        /// </summary>
        [CommandMethod("BTOOL", "BT_DYNBUILD", CommandFlags.Modal | CommandFlags.NoHistory)]
        public async void DynBuild()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument; var ed = doc.Editor; var db = doc.Database;
            var pts = DynamicBlockMaker.PendingPoints; DynamicBlockMaker.PendingPoints = null;
            string cont = DynamicBlockMaker.PendingContinue; DynamicBlockMaker.PendingContinue = null;
            string finish = DynamicBlockMaker.FinishScript(DynLogPath) + (cont != null ? "_" + cont + " " : "");
            if (pts == null || Convert.ToInt32(AcApp.GetSystemVariable("BLOCKEDITOR")) == 0)
            {
                DynLog(pts == null ? "3 BT_DYNBUILD: no pending data" : "3 BT_DYNBUILD: Block Editor is not open");
                if (pts != null) doc.SendStringToExecute(finish, true, false, false);
                else if (cont != null) doc.SendStringToExecute("_" + cont + " ", true, false, false);
                return;
            }
            object osmode = AcApp.GetSystemVariable("OSMODE");

            // which kind of input the running command asks for right now (filled by the prompt events)
            string asked = null, askedText = null; int events = 0;
            void Ask(string kind, string msg)
            {
                // the prompt text decides when it is clear (English or Japanese AutoCAD)
                string m = msg ?? "";
                if (m.IndexOf("parameter", StringComparison.OrdinalIgnoreCase) >= 0 && m.IndexOf("point", StringComparison.OrdinalIgnoreCase) < 0
                    || m.Contains("パラメータを選択")) kind = "entity";
                else if (m.IndexOf("object", StringComparison.OrdinalIgnoreCase) >= 0 || m.Contains("オブジェクト")) kind = "select";
                asked = kind; askedText = msg; events++; DynLog($"   prompt [{kind}] {m.Trim()}");
            }
            PromptPointOptionsEventHandler hPt = (o, a) => Ask("point", a.Options.Message);
            PromptEntityOptionsEventHandler hEnt = (o, a) => Ask("entity", a.Options.Message);
            PromptSelectionOptionsEventHandler hSel = (o, a) => Ask("select", a.Options.MessageForAdding);
            PromptKeywordOptionsEventHandler hKw = (o, a) => Ask("keyword", a.Options.Message);
            PromptStringOptionsEventHandler hStr = (o, a) => Ask("string", a.Options.Message);
            PromptDistanceOptionsEventHandler hDist = (o, a) => Ask("distance", a.Options.Message);
            PromptIntegerOptionsEventHandler hInt = (o, a) => Ask("integer", a.Options.Message);
            ed.PromptingForPoint += hPt; ed.PromptingForEntity += hEnt; ed.PromptingForSelection += hSel;
            ed.PromptingForKeyword += hKw; ed.PromptingForString += hStr; ed.PromptingForDistance += hDist; ed.PromptingForInteger += hInt;
            try
            {
                AcApp.SetSystemVariable("OSMODE", 0);
                try { AcApp.SetSystemVariable("BACTIONBARMODE", 1); } catch { }
                DynLog("3 BT_DYNBUILD started");
                await ed.CommandAsync("_.UCS", "_W");
                var (s, e, l) = pts.Value;
                var before = SpaceIds(db);
                // AutoCAD 2027 asks for the number of grips after the label location: 1 = only at the end point
                await ed.CommandAsync("_.BPARAMETER", "_Linear", s, e, l, "1");

                var moveIds = new System.Collections.Generic.List<ObjectId>();
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    foreach (var id in SpaceIds(db))
                        if (id.ObjectClass.IsDerivedFrom(Autodesk.AutoCAD.Runtime.RXObject.GetClass(typeof(Entity))))
                        {
                            var ent = (Entity)tr.GetObject(id, OpenMode.ForRead);
                            if (ent.Layer.Equals(BlockFactory.DynMoveLayer, StringComparison.OrdinalIgnoreCase) ||
                                ent.Layer.Equals(BlockFactory.DynMoveWipeLayer, StringComparison.OrdinalIgnoreCase)) moveIds.Add(id);
                        }
                    tr.Commit();
                }
                var added = SpaceIds(db).Where(x => !before.Contains(x)).ToList();
                DynLog("4 new objects: " + string.Join(", ", added.Select(x => x.ObjectClass.Name)) + $"; {moveIds.Count} objects to move");
                if (moveIds.Count == 0) return;

                // Move action: answer each prompt by its kind, so the order of the prompts does not matter.
                await ed.CommandAsync("_.ZOOM", "_E");
                var ss = SelectionSet.FromObjectIds(moveIds.ToArray());
                asked = null;
                await ed.CommandAsync("_.BACTIONTOOL", "_Move");
                bool picked = false, selected = false, pointDefault = false, pointSent = false;
                // AutoCAD 2027 does not raise an event for every prompt (the "select objects" prompt of BACTIONTOOL
                // raised none). Order from the 2027 help: parameter, objects, (parameter point). So: an unreported
                // prompt is the parameter until it was picked, then the objects until they were given.
                for (int step = 0; step < 8; step++)
                {
                    DynLog($"   step {step}: command in progress '{doc.CommandInProgress}'");
                    string kind = asked;
                    if (kind == null)
                    {
                        if (!picked) kind = "entity";
                        else if (!selected) kind = "select";
                        else if (!pointSent) kind = "point";        // "parameter point <Second>" – also not reported
                        else break;                                  // nothing more expected
                        DynLog($"   no prompt event – assuming [{kind}]");
                    }
                    asked = null;
                    if (kind == "entity") picked = true;
                    switch (kind)
                    {
                        case "entity":                               // select parameter: pick its label
                            await ed.CommandAsync(l); break;
                        case "select":                               // objects of the nut side
                            if (!selected) { selected = true; await ed.CommandAsync(ss, ""); }
                            else await ed.CommandAsync("");
                            break;
                        case "point":                                // parameter point [sTart/Second] <Second> / action location
                        case "keyword":
                            pointSent = true;
                            // "_Second" (keyword) instead of Enter: if no such prompt is open, AutoCAD only answers
                            // "unknown command" – an Enter would repeat the last command
                            if (!pointDefault) { pointDefault = true; await ed.CommandAsync("_Second"); }
                            else await ed.CommandAsync(l);
                            break;
                        default:                                     // keywords etc.: take the default
                            await ed.CommandAsync(""); break;
                    }
                }
                var afterAction = SpaceIds(db).Where(x => !before.Contains(x) && !added.Contains(x)).ToList();
                DynLog("5 move action done; new objects: " + (afterAction.Count == 0 ? "none (no action created!)" : string.Join(", ", afterAction.Select(x => x.ObjectClass.Name))));

                using (var tr = db.TransactionManager.StartTransaction())
                {
                    string wipe = LayerUtil.EnsureLayer(db, tr, DynamicBlockMaker.PendingWipeLayer ?? "01_WIPEOUT");
                    foreach (var id in moveIds)
                    {
                        if (id.IsErased) continue;
                        var ent = (Entity)tr.GetObject(id, OpenMode.ForWrite);
                        ent.Layer = ent.Layer.Equals(BlockFactory.DynMoveWipeLayer, StringComparison.OrdinalIgnoreCase) ? wipe : "0";
                    }
                    tr.Commit();
                }
                DynLog("6 layers back");
            }
            catch (System.Exception ex) { DynLog("BT_DYNBUILD error: " + ex.Message); }
            finally
            {
                ed.PromptingForPoint -= hPt; ed.PromptingForEntity -= hEnt; ed.PromptingForSelection -= hSel;
                ed.PromptingForKeyword -= hKw; ed.PromptingForString -= hStr; ed.PromptingForDistance -= hDist; ed.PromptingForInteger -= hInt;
                try { AcApp.SetSystemVariable("OSMODE", osmode); } catch { }
                // save + close the Block Editor and continue the insert – queued only now, so none of it can be
                // read as an answer to a prompt above
                doc.SendStringToExecute(finish, true, false, false);
            }
        }

        /// <summary>Is BACTIONTOOL (started from BT_DYNBUILD) still waiting for input?</summary>
        static bool ActionRunning(Document doc)
        {
            string c = doc.CommandInProgress ?? "";
            return c.IndexOf("BACTION", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>Objects of the space being edited (in the Block Editor: the block definition).</summary>
        static System.Collections.Generic.HashSet<ObjectId> SpaceIds(Database db)
        {
            var set = new System.Collections.Generic.HashSet<ObjectId>();
            using var tr = db.TransactionManager.StartOpenCloseTransaction();
            var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
            foreach (ObjectId id in space) set.Add(id);
            tr.Commit();
            return set;
        }

        static bool QueueDynamic(Document doc, BoltJob job, string continueCommand, ObjectId target = default)
        {
            RestoreDynName(doc);
            if (!BlockFactory.DynamicApplies(job)) return false;
            var ed = doc.Editor;
            if (Convert.ToInt32(AcApp.GetSystemVariable("BLOCKEDITOR")) != 0)
            {
                // the script stopped inside the Block Editor -> do not insert into the block being edited
                _dynTried = null; PendingJob = null;
                DynLog("stopped: Block Editor still open when the insert continued");
                throw new InvalidOperationException("the Block Editor is still open – the dynamic step did not finish. Close it with BCLOSE (discard changes) and insert again, or untick “Dynamic block”. Log: " + DynLogPath);
            }
            var j = job.Clone(); j.EnsureStack(); j.Role = BlockFactory.RoleAssembly;
            ObjectId btrId; string name;
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                btrId = BlockFactory.GetOrCreate(doc.Database, tr, j, BlockFactory.RoleAssembly);
                name = ((BlockTableRecord)tr.GetObject(btrId, OpenMode.ForRead)).Name;
                tr.Commit();
            }
            if (DynamicBlockMaker.IsDynamic(doc.Database, btrId)) { if (_dynTried != null) DynLog("OK – block is dynamic"); _dynTried = null; return false; }
            if (_dynTried != null)                           // the script already ran once for this request
            {
                _dynTried = null;
                DynLog("FAILED – block is not dynamic after the script");
                ed.WriteMessage($"\nBoltTool: could not make “{name}” dynamic – it is used as a normal block. Log: {DynLogPath}");
                return false;
            }
            // The script types the block name at the command line. A name with spaces would be cut there, so only
            // such a name gets a temporary form (spaces -> _); every other name stays as it is (size, parts, _DYN).
            string temp = name;
            if (name.Any(char.IsWhiteSpace))
            {
                temp = new string(name.Select(c => char.IsWhiteSpace(c) ? '_' : c).ToArray());
                using var trc = doc.Database.TransactionManager.StartOpenCloseTransaction();
                var btc = (BlockTable)trc.GetObject(doc.Database.BlockTableId, OpenMode.ForRead);
                if (btc.Has(temp)) temp += "_" + Guid.NewGuid().ToString("N").Substring(0, 4).ToUpperInvariant();
                trc.Commit();
            }
            string script = DynamicBlockMaker.Script(j, temp, DynLogPath);
            if (script == null)
            {
                ed.WriteMessage("\nBoltTool: no room for a dynamic parameter (clamp + gap must be at least 0.5 mm) – normal block used.");
                return false;
            }
            if (temp != name)
            {
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    var btr = (BlockTableRecord)tr.GetObject(btrId, OpenMode.ForWrite);
                    btr.Name = temp;
                    tr.Commit();
                }
                _dynBtr = btrId; _dynRealName = name;
            }
            _dynTried = name;
            PendingJob = job.Clone(); PendingTarget = target;
            DynLog($"---- {name} (temporary {temp}), output {job.Output}, view {job.ViewCode()}");
            ed.WriteMessage($"\nBoltTool: making “{name}” dynamic (Block Editor)…");
            DynamicBlockMaker.PendingContinue = continueCommand;   // BT_DYNBUILD queues it after closing the Block Editor
            doc.SendStringToExecute(script, true, false, false);
            return true;
        }

        internal static BoltToolWindow ShowWindow(int tab = -1)   // -1 = keep the tab from the last session
        {
            if (_window == null || !_window.IsLoaded)
            {
                _window = new BoltToolWindow();
                _window.Closed += (s, e) => _window = null;
                AcApp.ShowModelessWindow(_window);
            }
            else _window.Activate();
            _window.SelectTab(tab);
            return _window;
        }

        [CommandMethod("BTOOL", "BOLTTOOL", CommandFlags.Modal)]
        public void BoltTool() => ShowWindow();

        [CommandMethod("BTOOL", "BOLTTORQUE", CommandFlags.Modal)]
        public void BoltTorque() => ShowWindow(3);

        /// <summary>Select a Bolt Tool block and load its parameters into the window for editing.</summary>
        [CommandMethod("BTOOL", "BOLTEDIT", CommandFlags.Modal | CommandFlags.UsePickSet)]
        public void BoltEdit()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument; var ed = doc.Editor;
            ObjectId id = ObjectId.Null;
            var sel = ed.SelectImplied();
            if (sel.Status == PromptStatus.OK && sel.Value.Count == 1) id = sel.Value[0].ObjectId;
            else
            {
                var o = new PromptEntityOptions("\nSelect a Bolt Tool block: ");
                o.SetRejectMessage("\nOnly block references."); o.AddAllowedClass(typeof(BlockReference), false);
                var r = ed.GetEntity(o);
                if (r.Status != PromptStatus.OK) return;
                id = r.ObjectId;
            }
            BoltJob job;
            using (var tr = doc.Database.TransactionManager.StartOpenCloseTransaction())
            {
                var obj = tr.GetObject(id, OpenMode.ForRead);
                job = XDataUtil.Read(obj);
                // dynamic block: the nut side may have been moved with the dynamic grip -> take it over as clamp length
                if (job != null && job.Dynamic && obj is BlockReference dbr && DynamicBlockMaker.ReadDistance(dbr) is double dist)
                {
                    job.EnsureStack();
                    var f = (BlockFactory.Local(job, 1) - BlockFactory.Local(job, 0)).Length;   // block units per mm along the axis
                    var lay = Geometry.PartBuilder.ComputeLayout(job);
                    var first = lay.Parts.Where(p => p.Item != null && p.Item.Side == StackSide.Nut).OrderBy(p => p.X).FirstOrDefault();
                    if (f > 1e-9 && first != null)
                        job.ClampLength = Math.Max(0, Math.Round(dist / f - first.Item.Gap, 2));
                }
                tr.Commit();
            }
            if (job == null) { ed.WriteMessage("\nThis block was not created by the Bolt Tool."); return; }
            ShowWindow().LoadForEdit(job, id);
        }

        // ---------- internal commands started from the window (command context = safe document access)

        [CommandMethod("BTOOL", "BT_BOLTINSERT", CommandFlags.Modal | CommandFlags.NoHistory)]
        public void InsertPending()
        {
            var job = PendingJob; PendingJob = null;
            if (job == null) return;
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            try
            {
                if (QueueDynamic(doc, job, "BT_BOLTINSERT")) return;
                AssemblyEditor.Insert(doc, job);
            }
            catch (System.Exception ex) { doc.Editor.WriteMessage($"\nBoltTool error: {ex.Message}"); }
        }

        [CommandMethod("BTOOL", "BT_BOLTMAKE", CommandFlags.Modal | CommandFlags.NoHistory)]
        public void MakePending()
        {
            var job = PendingJob; PendingJob = null;
            if (job == null) return;
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            try
            {
                if (QueueDynamic(doc, job, "BT_BOLTMAKE")) return;
                var names = AssemblyEditor.CreateDefinitions(doc, job);
                doc.Editor.WriteMessage($"\nBoltTool: block definition(s) ready: {string.Join(", ", names)}");
            }
            catch (System.Exception ex) { doc.Editor.WriteMessage($"\nBoltTool error: {ex.Message}"); }
        }

        [CommandMethod("BTOOL", "BT_BOLTUPDATE", CommandFlags.Modal | CommandFlags.NoHistory)]
        public void UpdatePending()
        {
            var job = PendingJob; var id = PendingTarget;
            PendingJob = null; PendingTarget = ObjectId.Null;
            if (job == null || id.IsNull || id.IsErased) return;
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            if (id.Database != doc.Database) { doc.Editor.WriteMessage("\nBoltTool: the edited block is in another drawing."); return; }
            try
            {
                if (QueueDynamic(doc, job, "BT_BOLTUPDATE", id)) return;
                using var tr = doc.Database.TransactionManager.StartTransaction();
                var br = (BlockReference)tr.GetObject(id, OpenMode.ForWrite);
                AssemblyEditor.Apply(tr, br, job);
                tr.Commit();
                doc.Editor.WriteMessage("\nBoltTool: block updated.");
            }
            catch (System.Exception ex) { doc.Editor.WriteMessage($"\nBoltTool error: {ex.Message}"); }
        }

        internal static void Run(string command, BoltJob job, ObjectId target = default)
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            PendingJob = job.Clone();
            PendingTarget = target;
            _dynTried = null;                                  // a new request from the window
            doc.SendStringToExecute($"_{command} ", true, false, false);
        }
    }
}
