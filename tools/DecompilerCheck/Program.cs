/**********************************************************************\

 SparkIV
 Copyright (C) 2026  reditec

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

\**********************************************************************/

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using RageLib.GtaVI.Pc;
using RageLib.GtaVI.Scripting;

// Regression checks for the GTA VI script decompiler (README.md):
//   DecompilerCheck cases [dir] [--update]
//   DecompilerCheck scripts <folder of .zscript files> <game executable> [--dump <dir>] [--compare]
static class Program
{
    static int Main(string[] args)
    {
        if (args.Length >= 1 && args[0] == "cases")
        {
            string dir = args.Length > 1 && !args[1].StartsWith("--") ? args[1] : Path.Combine(AppContext.BaseDirectory, "cases");
            return Cases(dir, args.Contains("--update"));
        }
        if (args.Length >= 4 && args[0] == "opcode")
        {
            // opcode <folder> <exe> <number>: operand bytes of every occurrence, and the instructions around a sample
            var codec = ScriptCodecVI.FromExecutable(args[2]);
            int op = int.Parse(args[3]);
            var operands = new Dictionary<string, int>();
            int shown = 0;
            foreach (var f in Directory.GetFiles(args[1], "*.zscript"))
            {
                var p = Open(f);
                if (p == null) continue;
                var list = ScriptDisassemblerVI.Decode(p, codec, out _);
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i].Opcode != op) continue;
                    string k = list[i].Operands.Length + " bytes: " + Convert.ToHexString(list[i].Operands);
                    operands[k] = operands.TryGetValue(k, out int n) ? n + 1 : 1;
                    if (i + 1 < list.Count)
                    {
                        var nx = list[i + 1];
                        string nk = "next: " + OpcodesVI.Spec[nx.Opcode].Name + (OpcodesVI.Spec[nx.Opcode].Kind is OpKindVI.StoreLocals or OpKindVI.StoreArgs ? " " + Convert.ToHexString(nx.Operands) : "");
                        operands[nk] = operands.TryGetValue(nk, out int m) ? m + 1 : 1;
                    }
                    if (shown++ < 6)
                    {
                        Console.WriteLine($"-- {Path.GetFileName(f)} @ {list[i].Offset:X6}");
                        for (int j = Math.Max(0, i - 6); j < Math.Min(list.Count, i + 4); j++)
                            Console.WriteLine($"   {(j == i ? ">" : " ")} {list[j].Offset:X6} {list[j].Opcode,4} {OpcodesVI.Spec[list[j].Opcode].Name,-20} {Convert.ToHexString(list[j].Operands)}");
                    }
                }
            }
            foreach (var kv in operands.OrderByDescending(k => k.Value).Take(20)) Console.WriteLine($"{kv.Value,8:N0}  {kv.Key}");
            return 0;
        }
        if (args.Length >= 3 && args[0] == "underflows")
        {
            // where the "?" (slots taken from an empty stack) come from: instruction and the inferred effect before it
            var counts = new ConcurrentDictionary<string, int>();
            ScriptDecompilerVI.UnderflowProbe = what => counts.AddOrUpdate(what, 1, (_, n) => n + 1);
            Scripts(args[1], args[2], null, false);
            ScriptDecompilerVI.UnderflowProbe = null;
            Console.WriteLine($"{counts.Values.Sum():N0} slots from an empty stack:");
            foreach (var kv in counts.OrderByDescending(k => k.Value).Take(40)) Console.WriteLine($"{kv.Value,8:N0}  {kv.Key}");
            return 0;
        }
        if (args.Length >= 3 && args[0] == "scripts")
        {
            int di = Array.IndexOf(args, "--dump");
            return Scripts(args[1], args[2], di > 0 && di + 1 < args.Length ? args[di + 1] : null, args.Contains("--compare"));
        }
        Console.WriteLine("DecompilerCheck cases [dir] [--update]");
        Console.WriteLine("DecompilerCheck scripts <folder of .zscript files> <game executable> [--dump <dir>] [--compare]");
        return 2;
    }

    // ---------------------------------------------------------------- test cases

    /// <summary>
    /// Every <c>name.in.txt</c> (functions as the decompiler writes them before its text passes) through the passes,
    /// compared with <c>name.out.txt</c>. --update writes the outputs (check them by hand before committing).
    /// </summary>
    static int Cases(string dir, bool update)
    {
        int failed = 0, n = 0;
        foreach (string input in Directory.GetFiles(dir, "*.in.txt").OrderBy(f => f, StringComparer.Ordinal))
        {
            n++;
            string name = Path.GetFileName(input)[..^".in.txt".Length];
            string expectedPath = Path.Combine(dir, name + ".out.txt");
            string actual = Normalize(ScriptDecompilerVI.RunTextPasses(File.ReadAllText(input)));
            if (update)
            {
                File.WriteAllText(expectedPath, actual);
                Console.WriteLine("written  " + name);
                continue;
            }
            string expected = File.Exists(expectedPath) ? Normalize(File.ReadAllText(expectedPath)) : "";
            if (actual == expected) { Console.WriteLine("ok       " + name); continue; }
            failed++;
            Console.WriteLine("FAILED   " + name);
            var a = actual.Split('\n'); var e = expected.Split('\n');
            for (int i = 0; i < Math.Max(a.Length, e.Length); i++)
            {
                string al = i < a.Length ? a[i] : "<end>", el = i < e.Length ? e[i] : "<end>";
                if (al == el) continue;
                Console.WriteLine($"  line {i + 1}:\n    expected: {el}\n    actual:   {al}");
                break;
            }
        }
        Console.WriteLine(update ? $"{n} outputs written" : $"{n - failed} of {n} cases ok");
        return failed == 0 ? 0 : 1;
    }

    static string Normalize(string s) => s.Replace("\r\n", "\n").TrimEnd('\n', ' ') + "\n";

    // ---------------------------------------------------------------- whole scripts

    static int Scripts(string folder, string exe, string? dump, bool compare)
    {
        var codec = ScriptCodecVI.FromExecutable(exe);
        var files = Directory.GetFiles(folder, "*.zscript").OrderByDescending(f => new FileInfo(f).Length).ToArray();
        // program id -> file, for the libraries a script imports
        var byId = new Dictionary<uint, string>();
        foreach (var f in files)
        {
            using var fs = File.OpenRead(f);
            var h = new byte[16 + 0x118];
            if (fs.Read(h, 0, h.Length) == h.Length) byId[BitConverter.ToUInt32(h, 16 + 0x114)] = f;
        }
        var loaded = new ConcurrentDictionary<uint, Lazy<ScriptProgramVI?>>();
        Func<uint, (ScriptProgramVI, string)?> load = id =>
        {
            if (!byId.TryGetValue(id, out var f)) return null;
            var p = loaded.GetOrAdd(id, _ => new Lazy<ScriptProgramVI?>(() => Open(f))).Value;
            return p == null ? null : (p, Path.GetFileNameWithoutExtension(f));
        };

        Console.WriteLine($"{files.Length} scripts");
        var (stats, texts) = Run(files, codec, load);
        Print("decompiled", stats);
        if (dump != null)
        {
            Directory.CreateDirectory(dump);
            foreach (var kv in texts) File.WriteAllText(Path.Combine(dump, kv.Key + ".c"), kv.Value);
        }
        int problems = stats.MissingLabels > 9 || stats.DanglingElse > 0 || stats.StrayBreaks > 0 || stats.Unbalanced > 0 || stats.Errors > 0 ? 1 : 0;
        if (compare)
        {
            // the same with the merged-value passes off: those passes only move and copy code, so every function must
            // call the same functions
            ScriptDecompilerVI.ValuePassesOff = true;
            var (offStats, offTexts) = Run(files, codec, load);
            ScriptDecompilerVI.ValuePassesOff = false;
            Print("value passes off", offStats);
            int funcs = 0, differ = 0;
            foreach (var kv in texts)
            {
                if (!offTexts.TryGetValue(kv.Key, out var off)) continue;
                var a = Functions(kv.Value); var b = Functions(off);
                foreach (var f in a)
                {
                    if (!b.TryGetValue(f.Key, out var fb)) continue;
                    funcs++;
                    if (!Calls(f.Value).SetEquals(Calls(fb)))
                    {
                        if (differ++ < 5) Console.WriteLine($"  calls differ: {kv.Key} {f.Key}");
                    }
                }
            }
            Console.WriteLine($"compared {funcs:N0} functions: called functions differ in {differ}");
            if (differ > 0) problems = 1;
        }
        Console.WriteLine(problems == 0 ? "no structural problems" : "PROBLEMS FOUND (see above)");
        return problems;
    }

    static ScriptProgramVI? Open(string file) =>
        Rpf9Resource.TryOpen(File.ReadAllBytes(file), out _, out var system, out _) ? ScriptProgramVI.FromSystem(system.ToArray()) : null;

    sealed class Stats
    {
        public long Lines, Functions, Gotos, Labels, MissingLabels, DanglingElse, StrayBreaks, Unbalanced, DeadAfterJump,
                    Underflows, FailedFunctions, FunctionsWithGoto, Errors;
        public void Add(Stats o)
        {
            Lines += o.Lines; Functions += o.Functions; Gotos += o.Gotos; Labels += o.Labels; MissingLabels += o.MissingLabels;
            DanglingElse += o.DanglingElse; StrayBreaks += o.StrayBreaks; Unbalanced += o.Unbalanced;
            DeadAfterJump += o.DeadAfterJump; Underflows += o.Underflows; FailedFunctions += o.FailedFunctions;
            FunctionsWithGoto += o.FunctionsWithGoto; Errors += o.Errors;
        }
    }

    static (Stats, Dictionary<string, string>) Run(string[] files, ScriptCodecVI codec, Func<uint, (ScriptProgramVI, string)?> load)
    {
        var total = new Stats();
        var texts = new ConcurrentDictionary<string, string>();
        var started = DateTime.Now;
        Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount - 1) }, f =>
        {
            var s = new Stats();
            try
            {
                var program = Open(f);
                if (program == null) { s.Errors++; Console.WriteLine($"  not a script resource: {Path.GetFileName(f)}"); }
                else
                {
                    string text = ScriptDecompilerVI.Decompile(program, codec, load);
                    texts[Path.GetFileNameWithoutExtension(f)] = text;
                    Check(text, s);
                }
            }
            catch (Exception ex)
            {
                s.Errors++;
                Console.WriteLine($"  {Path.GetFileName(f)}: {ex.GetType().Name}: {ex.Message}");
            }
            lock (total) total.Add(s);
        });
        Console.WriteLine($"  ({(DateTime.Now - started).TotalSeconds:F0} s)");
        return (total, new Dictionary<string, string>(texts));
    }

    static void Print(string what, Stats s)
    {
        Console.WriteLine($"{what}: {s.Lines:N0} lines, {s.Functions:N0} functions ({100.0 * (s.Functions - s.FunctionsWithGoto) / Math.Max(1, s.Functions):F1} % without goto), " +
                          $"{s.Gotos:N0} gotos, {s.Labels:N0} labels, {s.Underflows:N0} unresolved stack slots, {s.FailedFunctions} failed functions, {s.Errors} errors");
        Console.WriteLine($"  checks: gotos to missing labels {s.MissingLabels} (known: 9), else without if {s.DanglingElse}, " +
                          $"break outside loop/switch {s.StrayBreaks}, unbalanced functions {s.Unbalanced}, lines after a jump {s.DeadAfterJump}");
    }

    // ---------------------------------------------------------------- structural checks

    static readonly Regex LabelLine = new(@"^\s*(L_[0-9A-F]+):$");
    static readonly Regex GotoRe = new(@"goto (L_[0-9A-F]+);");
    static readonly Regex Underflow = new(@"\(\?|, \?[,)}]|\{\?|\?->| = \?;|\?\[");
    static readonly Regex CallRe = new(@"([A-Za-z_][\w.:]*)\(");
    static readonly string[] LoopHeads = { "while (", "for (", "foreach (", "switch (" };

    static int Ind(string l) => l.Length - l.TrimStart().Length;

    /// <summary>The functions of a decompiled script: "// name @ offset" header -> body lines.</summary>
    static Dictionary<string, List<string>> Functions(string text)
    {
        var res = new Dictionary<string, List<string>>();
        string? name = null; List<string>? body = null;
        foreach (var l in text.Split('\n'))
        {
            string line = l.TrimEnd('\r');
            if (line.StartsWith("// ", StringComparison.Ordinal) && line.Contains(" @ ")) { name = line; continue; }
            if (line == "{" && name != null) { body = new List<string>(); continue; }
            if (line == "}" && name != null && body != null) { res[name] = body; name = null; body = null; continue; }
            body?.Add(line);
        }
        return res;
    }

    static HashSet<string> Calls(List<string> body)
    {
        var set = new HashSet<string>();
        foreach (var l in body)
            foreach (Match m in CallRe.Matches(l))
            {
                string c = m.Groups[1].Value;
                if (c is not ("if" or "while" or "for" or "switch" or "foreach")) set.Add(c);
            }
        return set;
    }

    static void Check(string text, Stats s)
    {
        s.Lines += text.Count(c => c == '\n');
        s.Underflows += Underflow.Matches(text).Count;
        s.FailedFunctions += Regex.Matches(text, "decompilation failed").Count;
        foreach (var body in Functions(text).Values)
        {
            s.Functions++;
            var labels = new HashSet<string>();
            int gotos = 0, balance = 0;
            foreach (var l in body)
            {
                var lm = LabelLine.Match(l);
                if (lm.Success) { labels.Add(lm.Groups[1].Value); s.Labels++; }
                string t = l.Trim();
                if (t == "{") balance++;
                else if (t == "}" || t.StartsWith("} while", StringComparison.Ordinal)) balance--;
            }
            if (balance != 0) s.Unbalanced++;
            for (int k = 0; k < body.Count; k++)
            {
                string l = body[k], t = l.Trim();
                foreach (Match m in GotoRe.Matches(l))
                {
                    gotos++;
                    if (!labels.Contains(m.Groups[1].Value)) s.MissingLabels++;
                }
                // else / else if right after the closing brace of its if
                if (t == "else" || t.StartsWith("else if (", StringComparison.Ordinal))
                {
                    int p = k - 1; while (p >= 0 && body[p].Trim().Length == 0) p--;
                    if (p < 0 || body[p].Trim() != "}" || Ind(body[p]) != Ind(l)) s.DanglingElse++;
                }
                // a statement right after a jump, in the same block
                if (t.StartsWith("return", StringComparison.Ordinal) && t.EndsWith(";", StringComparison.Ordinal) ||
                    t.StartsWith("goto L_", StringComparison.Ordinal) || t is "break;" or "continue;")
                {
                    int q = k + 1; while (q < body.Count && body[q].Trim().Length == 0) q++;
                    if (q < body.Count)
                    {
                        string u = body[q].Trim();
                        if (Ind(body[q]) == Ind(l) && !LabelLine.IsMatch(body[q]) && u != "}" && !u.StartsWith("case ", StringComparison.Ordinal) &&
                            !u.StartsWith("default:", StringComparison.Ordinal) && !u.StartsWith("//", StringComparison.Ordinal))
                            s.DeadAfterJump++;
                    }
                }
                // break with no loop or switch around it
                if (t == "break;" || t.EndsWith(") break;", StringComparison.Ordinal))
                {
                    if (LoopHeads.Any(h => t.StartsWith(h, StringComparison.Ordinal))) continue;
                    int cur = Ind(l); bool found = false;
                    for (int q = k - 1; q >= 0 && !found; q--)
                    {
                        string tq = body[q].Trim();
                        if (tq.Length == 0 || Ind(body[q]) >= cur) continue;
                        if (tq == "{") { cur = Ind(body[q]) + 1; continue; }
                        if (LabelLine.IsMatch(body[q])) continue;
                        if (tq == "do" || LoopHeads.Any(h => tq.StartsWith(h, StringComparison.Ordinal))) found = true;
                        cur = Ind(body[q]);
                    }
                    if (!found) s.StrayBreaks++;
                }
            }
            s.Gotos += gotos;
            if (gotos > 0) s.FunctionsWithGoto++;
        }
    }
}
