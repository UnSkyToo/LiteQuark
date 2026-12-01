using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace LiteQuark.Editor
{
    // UTF 1.1.33 can return zero AssertCount even for passing NUnit assertions.
    // Keep the actual check evidence across the Play Mode domain reload; NUnit owns pass/fail.
    [Serializable]
    internal sealed class FrameworkEvidence
    {
        public List<string> checks = new();
    }

    internal abstract class FrameworkFixture
    {
        private static FrameworkEvidence _evidence;

        [SetUp]
        public void BeginEvidence() => _evidence = new FrameworkEvidence();

        protected static void Check(bool condition, string message)
        {
            _evidence.checks.Add(message);
            Assert.IsTrue(condition, message);
        }

        [TearDown]
        public void EndEvidence()
        {
#if UNITY_EDITOR
            var run = SessionState.GetString("LiteQuark.Validation.FrameworkRun", "");
            if (run.Length > 0)
                SessionState.SetString(run + TestContext.CurrentContext.Test.FullName, JsonUtility.ToJson(_evidence));
#endif
            _evidence = null;
        }
    }
}
