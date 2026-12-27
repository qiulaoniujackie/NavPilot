using System;
using System.IO;
using System.Reflection;
class BindingsTest {
  static string managed;
  static Assembly Resolve(object sender, ResolveEventArgs e) {
    try {
      string n = new AssemblyName(e.Name).Name;
      string p = Path.Combine(managed, n + ".dll");
      if (File.Exists(p)) return Assembly.LoadFrom(p);
    } catch { }
    return null;
  }
  static int Main(string[] args) {
    try {
      managed = args[0];
      AppDomain.CurrentDomain.AssemblyResolve += Resolve;
      Assembly np = Assembly.Load(File.ReadAllBytes(args[1]));
      Console.WriteLine("NavPilot loaded: " + np.GetName());
      Type planner = np.GetType("NavPilot.BodyTransferPlanner");
      MethodInfo ensure = planner.GetMethod("EnsureReflection", BindingFlags.Static | BindingFlags.NonPublic);
      object ready = ensure.Invoke(null, null);
      Console.WriteLine("EnsureReflection result: " + ready);
      FieldInfo rf = planner.GetField("_reflectionReady", BindingFlags.Static | BindingFlags.NonPublic);
      Console.WriteLine("_reflectionReady: " + rf.GetValue(null));
      Assembly ksp = Assembly.LoadFrom(Path.Combine(managed, "Assembly-CSharp.dll"));
      Type tds = ksp.GetType("TransferDataSimple");
      Type tts = ksp.GetType("TransferTypeSimple");
      Console.WriteLine("Types: " + (tds != null) + " " + (tts != null));
      try {
        object data = Activator.CreateInstance(tds, new object[] { null, null });
        Console.WriteLine("TransferDataSimple constructed: " + (data != null));
        object tt = Activator.CreateInstance(tts);
        GC.SuppressFinalize(tt);
        Console.WriteLine("TransferTypeSimple constructed: " + (tt != null));
      } catch (Exception ex) {
        Console.WriteLine("Construct failed: " + ex.GetType().Name + ": " + ex.Message);
        if (ex.InnerException != null) Console.WriteLine(" inner: " + ex.InnerException.GetType().Name + ": " + ex.InnerException.Message);
      }
    } catch (Exception ex) {
      Console.WriteLine("FAILED: " + ex.ToString());
      return 1;
    }
    return 0;
  }
}
