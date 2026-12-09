using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

namespace Microsoft.VisualStudio.TestTools.UnitTesting
{
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class TestClassAttribute : Attribute { }

    [AttributeUsage(AttributeTargets.Method)]
    public sealed class TestMethodAttribute : Attribute { }

    [AttributeUsage(AttributeTargets.Method)]
    public sealed class TestInitializeAttribute : Attribute { }

    [AttributeUsage(AttributeTargets.Method)]
    public sealed class TestCleanupAttribute : Attribute { }

    public sealed class AssertFailedException : Exception
    {
        public AssertFailedException(string message) : base(message) { }
    }

    public static class Assert
    {
        public static void IsTrue(bool condition, string? message = null)
        {
            if (!condition)
                throw new AssertFailedException(message ?? "Expected condition to be true.");
        }

        public static void IsFalse(bool condition, string? message = null)
        {
            if (condition)
                throw new AssertFailedException(message ?? "Expected condition to be false.");
        }

        public static void AreEqual<T>(T expected, T actual, string? message = null)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
                throw new AssertFailedException(message ?? $"Expected <{expected}>, Actual <{actual}>.");
        }

        public static void AreNotEqual<T>(T notExpected, T actual, string? message = null)
        {
            if (EqualityComparer<T>.Default.Equals(notExpected, actual))
                throw new AssertFailedException(message ?? $"Expected value not equal to <{notExpected}>.");
        }

        public static void IsNull(object? value, string? message = null)
        {
            if (value is not null)
                throw new AssertFailedException(message ?? $"Expected null, Actual <{value}>.");
        }

        public static void IsNotNull(object? value, string? message = null)
        {
            if (value is null)
                throw new AssertFailedException(message ?? "Expected non-null value.");
        }

        public static void Fail(string? message = null)
        {
            throw new AssertFailedException(message ?? "Assertion failed.");
        }

        public static TException ThrowsException<TException>(Action action, string? message = null)
            where TException : Exception
        {
            try
            {
                action();
            }
            catch (TException ex)
            {
                return ex;
            }
            catch (Exception ex)
            {
                throw new AssertFailedException(message ?? $"Expected {typeof(TException).Name}, got {ex.GetType().Name}: {ex.Message}");
            }
            throw new AssertFailedException(message ?? $"Expected {typeof(TException).Name}, but no exception was thrown.");
        }

        public static async Task<TException> ThrowsExceptionAsync<TException>(Func<Task> action, string? message = null)
            where TException : Exception
        {
            try
            {
                await action().ConfigureAwait(false);
            }
            catch (TException ex)
            {
                return ex;
            }
            catch (Exception ex)
            {
                throw new AssertFailedException(message ?? $"Expected {typeof(TException).Name}, got {ex.GetType().Name}: {ex.Message}");
            }
            throw new AssertFailedException(message ?? $"Expected {typeof(TException).Name}, but no exception was thrown.");
        }
    }

    public static class StringAssert
    {
        public static void Contains(string? value, string substring, string? message = null)
        {
            if (value == null || !value.Contains(substring, StringComparison.Ordinal))
                throw new AssertFailedException(message ?? $"Expected '{value}' to contain '{substring}'.");
        }
    }
}

namespace WiFiGameOptimizer.Tests.OfflineRunner
{
    using Microsoft.VisualStudio.TestTools.UnitTesting;

    static class Program
    {
        [STAThread]
        static int Main()
        {
            var assembly = typeof(Program).Assembly;
            var testClasses = assembly.GetTypes()
                .Where(t => t.IsClass && !t.IsAbstract && t.GetCustomAttribute<TestClassAttribute>() != null)
                .OrderBy(t => t.FullName, StringComparer.Ordinal)
                .ToArray();

            int total = 0;
            int passed = 0;
            int failed = 0;

            foreach (var cls in testClasses)
            {
                var initMethods = cls.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .Where(m => m.GetCustomAttribute<TestInitializeAttribute>() != null)
                    .ToArray();
                var cleanupMethods = cls.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .Where(m => m.GetCustomAttribute<TestCleanupAttribute>() != null)
                    .ToArray();
                var testMethods = cls.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .Where(m => m.GetCustomAttribute<TestMethodAttribute>() != null)
                    .OrderBy(m => m.Name, StringComparer.Ordinal)
                    .ToArray();

                foreach (var method in testMethods)
                {
                    total++;
                    string fullName = $"{cls.Name}.{method.Name}";
                    object? instance = null;
                    try
                    {
                        instance = Activator.CreateInstance(cls);
                        foreach (var init in initMethods)
                            InvokeMethod(instance!, init);
                        InvokeMethod(instance!, method);
                        passed++;
                        Console.WriteLine($"PASS  {fullName}");
                    }
                    catch (Exception ex)
                    {
                        failed++;
                        var inner = ex is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : ex;
                        Console.WriteLine($"FAIL  {fullName}: {inner.GetType().Name}: {inner.Message}");
                    }
                    finally
                    {
                        if (instance != null)
                        {
                            foreach (var cleanup in cleanupMethods)
                            {
                                try { InvokeMethod(instance, cleanup); }
                                catch (Exception cex)
                                {
                                    Console.WriteLine($"WARN  {fullName} cleanup: {cex.Message}");
                                }
                            }
                        }
                    }
                }
            }

            Console.WriteLine();
            Console.WriteLine($"SUMMARY: Total={total}, Passed={passed}, Failed={failed}");
            return failed == 0 && total > 0 ? 0 : 1;
        }

        static void InvokeMethod(object instance, MethodInfo method)
        {
            object? result = method.Invoke(instance, null);
            if (result is Task task)
                task.GetAwaiter().GetResult();
        }
    }
}
