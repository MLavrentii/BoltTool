using System;
using System.Globalization;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using BoltToolApp.Data;
using BoltToolApp.Geometry;

namespace BoltToolApp.Cad
{
    /// <summary>
    /// Turns a one-block 2D assembly into a real AutoCAD dynamic block. The .NET API cannot create dynamic
    /// parameters, so this writes a small AutoLISP script that runs the Block Editor:
    ///   -BEDIT name → BPARAMETER Linear (head-side contact face → inner face of the first nut-side part, 1 grip)
    ///   → BACTIONTOOL Move with all entities on the temporary layers BT_DYN_MOVE / BT_DYN_MOVEW
    ///   → those entities back to layer 0 / the wipeout layer → BSAVE → BCLOSE → purge the temporary layers.
    /// The result works in any AutoCAD without the plugin.
    /// </summary>
    public static class DynamicBlockMaker
    {
        static string N(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);
        static string Pt(Point3d p) => $"\"{N(p.X)},{N(p.Y)}\"";
        static string Q(string s) => "\"" + (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

        /// <summary>Linear parameter points in block coordinates: start, end (= grip), label location. null = not possible.</summary>
        public static (Point3d start, Point3d end, Point3d label)? ParameterPoints(BoltJob job)
        {
            var lay = PartBuilder.ComputeLayout(job);
            var nutSide = lay.Parts.Where(p => p.Item != null && p.Item.Side == StackSide.Nut).OrderBy(p => p.X).ToList();
            if (nutSide.Count == 0) return null;
            double xs = lay.ClampStart, xe = nutSide[0].X;
            if (xe - xs < 0.5) return null;                                  // a linear parameter needs two different points
            var axis = BlockFactory.Local(job, 1) - BlockFactory.Local(job, 0);
            if (axis.Length < 1e-9) return null;
            var perp = new Vector3d(-axis.Y, axis.X, 0).GetNormal();
            if (perp.Y < 0 || (Math.Abs(perp.Y) < 1e-9 && perp.X < 0)) perp = -perp;   // above the bolt
            double rim = nutSide.Max(p => p.OuterR) * job.Scale;
            var a = BlockFactory.LocalPoint(job, BlockFactory.RoleAssembly, xs) + perp * rim;
            var b = BlockFactory.LocalPoint(job, BlockFactory.RoleAssembly, xe) + perp * rim;
            var label = a + (b - a) / 2 + perp * Math.Max(4 * job.Scale, 0.35 * rim);
            return (a, b, label);
        }

        // ---- data for BT_DYNBUILD (runs inside the Block Editor) ----
        internal static (Point3d start, Point3d end, Point3d label)? PendingPoints;
        internal static string PendingWipeLayer;
        internal static string PendingContinue;   // command to run after the Block Editor is closed

        /// <summary>Saves and closes the Block Editor, removes the temporary layers (queued by BT_DYNBUILD at its end).</summary>
        public static string FinishScript(string logPath)
        {
            string mv = BlockFactory.DynMoveLayer, mw = BlockFactory.DynMoveWipeLayer;
            var lines = new[]
            {
                "_.BSAVE",
                "(if bt:log (bt:log \"7 saved\"))",
                "_.BCLOSE",
                "(if bt:log (bt:log \"8 closed\"))",
                $"(progn (command \"_.-PURGE\" \"_LA\" \"{mv},{mw}\" \"_N\") (if bt:log (bt:log \"9 done\")) (princ))",
            };
            return "\u0003\u0003" + string.Join("\n", lines) + "\n";      // Esc Esc first: close any prompt left open
        }

        /// <summary>
        /// Command-line input (one answer per line, like typing) that opens the Block Editor, lets the plugin command
        /// BT_DYNBUILD add the parameter and the move action (it finds the parameter and the nut-side objects itself
        /// and hands them over as objects – nothing to pick by hand), then saves and closes the Block Editor.
        /// <paramref name="blockName"/> must not contain spaces (the caller renames the block temporarily).
        /// </summary>
        public static string Script(BoltJob job, string blockName, string logPath)
        {
            var pp = ParameterPoints(job);
            if (pp == null) return null;
            PendingPoints = pp;
            PendingWipeLayer = string.IsNullOrWhiteSpace(job.WipeoutLayer) ? "01_WIPEOUT" : job.WipeoutLayer;
            var lines = new System.Collections.Generic.List<string>
            {
                "(defun bt:log (m / f) (if (setq f (open " + Q(logPath) + " \"a\")) (progn (write-line (strcat m \"  CMDACTIVE=\" (itoa (getvar \"CMDACTIVE\")) \" BLOCKEDITOR=\" (itoa (getvar \"BLOCKEDITOR\"))) f) (close f))) (princ))",
                $"(bt:log \"1 start {blockName}\")",
                "_.-BEDIT", blockName,
                "(bt:log \"2 block editor open\")",
                "_BT_DYNBUILD",                                  // parameter + move action, then it queues FinishScript
            };
            return string.Join("\n", lines) + "\n";
        }

        /// <summary>Is the definition already a dynamic block?</summary>
        public static bool IsDynamic(Database db, ObjectId btrId)
        {
            using var tr = db.TransactionManager.StartOpenCloseTransaction();
            var btr = (BlockTableRecord)tr.GetObject(btrId, OpenMode.ForRead);
            bool dyn = btr.IsDynamicBlock;
            tr.Commit();
            return dyn;
        }

        /// <summary>Current value of the linear parameter of a dynamic reference (block units), or null.</summary>
        public static double? ReadDistance(BlockReference br)
        {
            if (!br.IsDynamicBlock) return null;
            foreach (DynamicBlockReferenceProperty p in br.DynamicBlockReferencePropertyCollection)
                if (!p.ReadOnly && p.PropertyName.StartsWith("Distance", StringComparison.OrdinalIgnoreCase) && p.Value is double d)
                    return d;
            return null;
        }
    }
}
