using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;

class RouteTest
{
    static string managed;
    static Assembly np;
    static Assembly ksp;
    static Type cbType;
    static Type odType;
    static Type orbitType;
    static int nextId = 1;

    static Assembly Resolve(object sender, ResolveEventArgs e)
    {
        try
        {
            string n = new AssemblyName(e.Name).Name;
            string p = Path.Combine(managed, n + ".dll");
            if (File.Exists(p)) return Assembly.LoadFrom(p);
        }
        catch { }
        return null;
    }

    static FieldInfo FindField(Type t, string name)
    {
        Type cur = t;
        while (cur != null)
        {
            FieldInfo f = cur.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            if (f != null) return f;
            cur = cur.BaseType;
        }
        return null;
    }

    static void MarkAlive(object o)
    {
        FieldInfo cp = FindField(o.GetType(), "m_CachedPtr");
        if (cp != null) cp.SetValue(o, new IntPtr(nextId++));
        FieldInfo id = FindField(o.GetType(), "m_InstanceID");
        if (id != null) id.SetValue(o, nextId++);
        GC.SuppressFinalize(o);
    }

    static object MakeBody(string name, bool isStar, object parent, double semiMajorAxis)
    {
        object body = FormatterServices.GetUninitializedObject(cbType);
        FindField(cbType, "bodyName").SetValue(body, name);
        FindField(cbType, "isStar").SetValue(body, isStar);
        object orbit = FormatterServices.GetUninitializedObject(orbitType);
        FindField(orbitType, "referenceBody").SetValue(orbit, parent);
        FindField(orbitType, "semiMajorAxis").SetValue(orbit, semiMajorAxis);
        object driver = FormatterServices.GetUninitializedObject(odType);
        FindField(odType, "orbit").SetValue(driver, orbit);
        MarkAlive(driver);
        FindField(cbType, "orbitDriver").SetValue(body, driver);
        MarkAlive(body);
        return body;
    }

    static string NameOf(object body)
    {
        return (string)FindField(cbType, "bodyName").GetValue(body);
    }

    static void SetParent(object body, object parent)
    {
        object driver = FindField(cbType, "orbitDriver").GetValue(body);
        object orbit = FindField(odType, "orbit").GetValue(driver);
        FindField(orbitType, "referenceBody").SetValue(orbit, parent);
    }

    static int failures = 0;

    static void Expect(object source, object target, string expected)
    {
        MethodInfo build = np.GetType("NavPilot.BodyRoutePlanner").GetMethod("BuildRoute", BindingFlags.Public | BindingFlags.Static);
        object[] args = new object[] { source, target, null };
        try
        {
            object route = build.Invoke(null, args);
            string error = (string)args[2];
            if (route == null)
            {
                Console.WriteLine("FAIL (null route): " + expected + " error=" + error);
                failures++;
                return;
            }
            object bodiesObj = route.GetType().GetField("Bodies").GetValue(route);
            List<object> bodies = new List<object>();
            foreach (object b in (System.Collections.IEnumerable)bodiesObj) bodies.Add(b);
            List<string> names = new List<string>();
            foreach (object b in bodies) names.Add(NameOf(b));
            string actual = string.Join(">", names.ToArray());
            if (actual != expected)
            {
                Console.WriteLine("FAIL: expected=" + expected + " actual=" + actual + " error=" + error);
                failures++;
            }
            else
            {
                Console.WriteLine("OK: " + actual);
            }
        }
        catch (Exception ex)
        {
            Exception inner = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
            Console.WriteLine("FAIL EXCEPTION for " + expected + ": " + inner.ToString());
            failures++;
        }
    }

    static int Main(string[] args)
    {
        try
        {
            managed = args[0];
            AppDomain.CurrentDomain.AssemblyResolve += Resolve;
            np = Assembly.Load(File.ReadAllBytes(args[1]));
            ksp = Assembly.LoadFrom(Path.Combine(managed, "Assembly-CSharp.dll"));
            cbType = ksp.GetType("CelestialBody");
            odType = ksp.GetType("OrbitDriver");
            orbitType = ksp.GetType("Orbit");
            if (cbType == null || odType == null || orbitType == null)
            {
                Console.WriteLine("Missing KSP types");
                return 2;
            }

            object sun = MakeBody("Sun", true, null, 0.0);
            // Stock KSP's Sun reports itself as its own reference body. Reproduce
            // that here to make sure the route/destination traversal cannot loop.
            SetParent(sun, sun);
            object moho = MakeBody("Moho", false, sun, 5263138304.0);
            object eve = MakeBody("Eve", false, sun, 9832684544.0);
            object kerbin = MakeBody("Kerbin", false, sun, 13599840256.0);
            object duna = MakeBody("Duna", false, sun, 20726155264.0);
            object dres = MakeBody("Dres", false, sun, 40839348203.0);
            object jool = MakeBody("Jool", false, sun, 68773560320.0);
            object eeloo = MakeBody("Eeloo", false, sun, 90188820128.0);
            object mun = MakeBody("Mun", false, kerbin, 12000000.0);
            object minmus = MakeBody("Minmus", false, kerbin, 47000000.0);
            object gilly = MakeBody("Gilly", false, eve, 31500000.0);
            object ike = MakeBody("Ike", false, duna, 3200000.0);
            object laythe = MakeBody("Laythe", false, jool, 27184000.0);
            object vall = MakeBody("Vall", false, jool, 43152000.0);
            object[] allBodies = new object[]
            {
                sun, moho, eve, kerbin, duna, dres, jool, eeloo,
                mun, minmus, gilly, ike, laythe, vall
            };

            Expect(kerbin, duna, "Kerbin>Duna");
            Expect(kerbin, mun, "Kerbin>Mun");
            Expect(mun, kerbin, "Mun>Kerbin");
            Expect(mun, minmus, "Mun>Kerbin>Minmus");
            Expect(kerbin, laythe, "Kerbin>Jool>Laythe");
            Expect(mun, laythe, "Mun>Kerbin>Jool>Laythe");
            Expect(laythe, mun, "Laythe>Jool>Kerbin>Mun");
            Expect(laythe, vall, "Laythe>Jool>Vall");
            Expect(gilly, ike, "Gilly>Eve>Duna>Ike");
            Expect(kerbin, ike, "Kerbin>Duna>Ike");
            Expect(ike, gilly, "Ike>Duna>Eve>Gilly");
            Expect(moho, kerbin, "Moho>Kerbin");
            // Expected failures: source==target, stars.
            MethodInfo build = np.GetType("NavPilot.BodyRoutePlanner").GetMethod("BuildRoute", BindingFlags.Public | BindingFlags.Static);
            object[] sameArgs = new object[] { mun, mun, null };
            object sameRoute = build.Invoke(null, sameArgs);
            if (sameRoute != null) { Console.WriteLine("FAIL: same-body route should be rejected"); failures++; }
            else Console.WriteLine("OK: same-body rejected: " + (string)sameArgs[2]);

            object[] starArgs = new object[] { sun, duna, null };
            object starRoute = build.Invoke(null, starArgs);
            if (starRoute != null) { Console.WriteLine("FAIL: star-source route should be rejected"); failures++; }
            else Console.WriteLine("OK: star-source rejected: " + (string)starArgs[2]);

            // Test the UI destination ordering through the overload that takes
            // an explicit body list (avoids FlightGlobals' Unity static ctor).
            System.Collections.IList typedBodies = (System.Collections.IList)Activator.CreateInstance(
                typeof(List<>).MakeGenericType(cbType));
            foreach (object b in allBodies) typedBodies.Add(b);
            Type enumerableType = typeof(IEnumerable<>).MakeGenericType(cbType);
            MethodInfo getAll = np.GetType("NavPilot.BodyRoutePlanner").GetMethod(
                "GetAllDestinations", BindingFlags.Public | BindingFlags.Static, null,
                new Type[] { cbType, enumerableType }, null);
            CheckDestinations(getAll, typedBodies, kerbin,
                "Mun,Minmus,Moho,Eve,Gilly,Duna,Ike,Dres,Jool,Laythe,Vall,Eeloo");
            CheckDestinations(getAll, typedBodies, mun,
                "Kerbin,Moho,Eve,Gilly,Minmus,Duna,Ike,Dres,Jool,Laythe,Vall,Eeloo");

            Console.WriteLine(failures == 0 ? "ROUTE TESTS PASSED" : ("ROUTE TESTS FAILED: " + failures));
            return failures == 0 ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.WriteLine("HARNESS EXCEPTION: " + ex.ToString());
            return 3;
        }
    }

    static void CheckDestinations(MethodInfo getAll, object bodies, object source, string expected)
    {
        try
        {
            object result = getAll.Invoke(null, new object[] { source, bodies });
            List<string> names = new List<string>();
            foreach (object body in (System.Collections.IEnumerable)result)
            {
                names.Add(NameOf(body));
            }
            string actual = string.Join(",", names.ToArray());
            if (actual == expected)
            {
                Console.WriteLine("OK destinations: " + actual);
            }
            else
            {
                Console.WriteLine("FAIL destinations: expected=" + expected + " actual=" + actual);
                failures++;
            }
        }
        catch (Exception ex)
        {
            Exception inner = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
            Console.WriteLine("FAIL destinations EXCEPTION for " + NameOf(source) + ": " + inner.ToString());
            failures++;
        }
    }
}
