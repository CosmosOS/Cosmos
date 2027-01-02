using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Cosmos.Kernel.System.Diagnostics;
using Cosmos.TestRunner.Framework;
using StackFrame = System.Diagnostics.StackFrame;
using StackFrameExtensions = System.Diagnostics.StackFrameExtensions;
using StackTrace = System.Diagnostics.StackTrace;
using Sys = Cosmos.Kernel.System;
using TR = Cosmos.TestRunner.Framework.TestRunner;

namespace Cosmos.Kernel.Tests.TypeCasting;

public class Kernel : Sys.Kernel
{
    protected override void BeforeRun()
    {
        Log.WriteString("[TypeCasting Tests] Starting test suite\n");
        TR.Start("TypeCasting Tests", expectedTests: 39 + NestedThrowTests.TestCount);

        // Class hierarchy type checks (RhTypeCast_IsInstanceOfClass)
        TR.Run("IsInstanceOfClass_AnimalIsDog", TestIsInstanceOfClass);

        // Interface type checks (RhTypeCast_IsInstanceOfInterface)
        TR.Run("IsInstanceOfInterface_IFlyable", TestIsInstanceOfInterface);

        // Interface explicit cast checks (RhTypeCast_CheckCastInterface)
        TR.Run("CheckCastInterface_ValidAndInvalid", TestCheckCastInterface);

        // Multi-type pattern matching (RhTypeCast_IsInstanceOfAny)
        TR.Run("IsInstanceOfAny_MultiPattern", TestIsInstanceOfAny);

        // Generic invariance and covariance
        TR.Run("Generics_InvarianceCovariance", TestGenericsInvarianceCovariance);

        // Delegate contravariance
        TR.Run("Delegate_Contravariance", TestDelegateContravariance);

        // Array covariance
        TR.Run("Array_Covariance", TestArrayCovariance);

        // Custom generic variance
        TR.Run("CustomVariance_ProducerConsumer", TestCustomGenericVariance);

        // IEnumerable covariance
        TR.Run("IEnumerable_Covariance", TestIEnumerableCovariance);

        // Exception handling tests
        TR.Run("TryCatch_Basic", TestTryCatchBasic);
        TR.Run("TryCatch_BaseType", TestTryCatchBaseType);
        TR.Run("TryCatch_Message", TestTryCatchMessage);
        TR.Run("TryCatch_Filter_When", TestTryCatchFilterWhen);
        TR.Run("TryCatch_Filter_WhenFalse", TestTryCatchFilterWhenFalse);
        TR.Run("TryFinally", TestTryFinally);
        TR.Run("TryFinally_RunsBeforeOuterCatch", TestFinallyRunsBeforeOuterCatch);
        TR.Run("TryFinally_RunsInUnwoundFrames", TestFinallyRunsInUnwoundFrames);
        TR.Run("TryFinally_FilterRunsFirst", TestFilterRunsBeforeFinally);
        TR.Run("TryFinally_UsingDisposesOnThrow", TestUsingDisposesOnThrow);
        TR.Run("TryFinally_ThrowReplacesException", TestFinallyThrowReplacesException);
        TR.Run("TryFinally_CatchThrowRunsFinallyOnce", TestCatchThrowRunsFinallyOnce);
        TR.Run("FilterAndCatchResume", TestFilterAndCatchResume);
        TR.Run("TryCatch_ConsoleWriteLineExMessage", TestTryCatchConsoleWriteLineExMessage);
        TR.Run("TryCatch_TypedClauseSkipsOtherTypes", TestTypedClauseSkipsOtherTypes);
        TR.Run("TryCatch_TypedClauseSkipsToCaller", TestTypedClauseSkipsToCaller);
        TR.Run("TryCatch_DeepThrow", TestDeepThrow);
        TR.Run("TryCatch_BareCatchThrowsCustom", TestBareCatchThrowsCustom);
        TR.Run("TryCatch_InsideCatch", TestTryCatchInsideCatch);
        TR.Run("TryCatch_InsideCatch_ThenRethrow", TestTryCatchInsideCatchThenRethrow);
        TR.Run("TryCatch_InsideCatch_ThrowsToEnclosingTry", TestNestedCatchThrowsToEnclosingTry);
        TR.Run("TryCatch_InsideCatch_NonTrivialFrame", TestTryCatchInsideCatchNonTrivialFrame);
        TR.Run("TryCatch_InsideFinally", TestTryCatchInsideFinally);
        TR.Run("TryFinally_InsideCatch", TestTryFinallyInsideCatch);
        TR.Run("TryCatch_CatchThrows_100Levels", TestCatchThrowsOnEveryLevel);
        TR.Run("TryCatch_Filter_CatchesItsOwn", TestFilterCatchesItsOwn);
        TR.Run("TryCatch_Filter_ThatThrows_IsFalse", TestFilterThatThrowsIsFalse);
        TR.Run("TryCatch_StackTrace_NamesThrowingCatch", TestStackTraceNamesThrowingCatch);
        TR.Run("TryCatch_StackTrace_TextNamesMethods", TestStackTraceTextNamesMethods);
        TR.Run("StackFrame_NativeImageBase_IsKernelStart", TestNativeImageBaseIsKernelStart);

        // Throws from a catch or a finally that is still running
        NestedThrowTests.RunAll();

        Log.WriteString("[TypeCasting Tests] All tests completed\n");
        TR.Finish();
    }

    protected override void Run()
    {
        // All tests ran in BeforeRun; stop the main loop after one iteration
        Stop();
    }

    protected override void AfterRun()
    {
        // Flush coverage data and signal QEMU to terminate
        TR.Complete();
        Cosmos.Kernel.System.Power.Halt();
    }

    // ==================== Class Hierarchy Tests ====================

    private static void TestIsInstanceOfClass()
    {
        Animal animal = new Dog();

        // Deliberate type check against the static type: exercises the runtime isinst path.
#pragma warning disable IDE0150
        bool isAnimal = animal is Animal;
#pragma warning restore IDE0150
        bool isDog = animal is Dog;
        bool isBird = animal is Bird;

        Assert.True(isAnimal, "Dog instance is Animal");
        Assert.True(isDog, "Dog instance is Dog");
        Assert.True(!isBird, "Dog instance is not Bird");
    }

    // ==================== Interface Tests ====================

    private static void TestIsInstanceOfInterface()
    {
        Bird bird = new Bird();
        Dog dog = new Dog();

        bool birdCanFly = bird is IFlyable;
        bool dogCanFly = dog is IFlyable;

        // Value type implementing interface
        TestPoint tp = new TestPoint { X = 2, Y = 3 };
        ITestPoint? itp = tp;
        // Deliberate type check against the static type: exercises isinst on a boxed value type.
#pragma warning disable IDE0150
        bool pointIsTestPoint = itp is ITestPoint;
#pragma warning restore IDE0150

        Assert.True(birdCanFly, "Bird implements IFlyable");
        Assert.True(!dogCanFly, "Dog does not implement IFlyable");
        Assert.True(pointIsTestPoint, "TestPoint implements ITestPoint");
    }

    private static void TestCheckCastInterface()
    {
        TestPoint tp = new TestPoint { X = 2, Y = 3 };
        Dog dog = new Dog();

        bool validCastWorked;
        bool invalidCastThrew;

        // Valid cast: value type to its interface (Add exception handling when implemented)
        ITestPoint castOk = tp;
        validCastWorked = castOk.Value == 5;

        // Invalid cast: should throw InvalidCastException (For now do a safe cast until exception handling is implemented)
        invalidCastThrew = (dog as IFlyable) == null;

        Assert.True(validCastWorked, "Valid interface cast works");
        Assert.True(invalidCastThrew, "Invalid interface cast throws InvalidCastException");
    }

    // ==================== Multi-type Pattern Tests ====================

    private static void TestIsInstanceOfAny()
    {
        static bool MatchIntStringAnimal(object o) => o is int or string or Dog;

        object o1 = 123;
        object o2 = new Dog();
        object o3 = 3.1415; // double

        bool matchesInt = MatchIntStringAnimal(o1);
        bool matchesDog = MatchIntStringAnimal(o2);
        bool matchesDouble = MatchIntStringAnimal(o3);

        Assert.True(matchesInt, "Pattern matches int");
        Assert.True(matchesDog, "Pattern matches Dog");
        Assert.True(!matchesDouble, "Pattern does not match double");
    }

    // ==================== Generic Variance Tests ====================

    private static void TestGenericsInvarianceCovariance()
    {
        List<Dog> dogList = new() { new Dog(), new Dog() };

        bool isListAnimal = dogList is List<Animal>;
        bool isIEnumerableAnimal = dogList is IEnumerable<Animal>;

        Assert.True(!isListAnimal, "List<T> is invariant - List<Dog> is not List<Animal>");
        Assert.True(isIEnumerableAnimal, "IEnumerable<out T> is covariant - List<Dog> is IEnumerable<Animal>");
    }

    private static void TestDelegateContravariance()
    {
        Action<Animal> actAnimal = delegate { };
        bool isActionDog = actAnimal is Action<Dog>;

        Assert.True(isActionDog, "Action<in T> is contravariant - Action<Animal> is Action<Dog>");
    }

    private static void TestArrayCovariance()
    {
        Dog[] dogArray = new[] { new Dog(), new Dog() };
        bool isAnimalArray = dogArray is Animal[];

        Assert.True(isAnimalArray, "Dog[] is Animal[] (array covariance)");

        if (isAnimalArray)
        {
            // Also verify assignment via base-typed array reference works
            Animal[] animalArrayRef = dogArray;
            animalArrayRef[0] = new Dog();
            Assert.True(true, "Assignment via base-typed array reference works");
        }
    }

    private static void TestCustomGenericVariance()
    {
        DogProducer producer = new();
        AnimalConsumer consumer = new();

        bool producerIsAnimalProducer = producer is IProducer<Animal>;
        bool consumerIsDogConsumer = consumer is IConsumer<Dog>;

        Assert.True(producerIsAnimalProducer, "IProducer<out T> covariance - DogProducer is IProducer<Animal>");
        Assert.True(consumerIsDogConsumer, "IConsumer<in T> contravariance - AnimalConsumer is IConsumer<Dog>");
    }

    private static void TestIEnumerableCovariance()
    {
        string[] strArray = new[] { "a", "b", "c" };
        bool isIEnumerableObject = strArray is IEnumerable<object>;

        Assert.True(isIEnumerableObject, "string[] is IEnumerable<object> (covariance)");
    }

    // ==================== Exception Handling Tests ====================

    private static void TestTryCatchBasic()
    {
        bool caughtException = false;
        try
        {
            throw new InvalidOperationException("Test exception");
        }
        catch (InvalidOperationException)
        {
            caughtException = true;
        }

        Assert.True(caughtException, "Exception should have been caught");
    }

    private static void TestTryCatchBaseType()
    {
        bool caughtException = false;
        try
        {
            throw new InvalidOperationException("Test");
        }
        catch (Exception)
        {
            caughtException = true;
        }

        Assert.True(caughtException, "Base Exception type should catch derived exceptions");
    }

    private static void TestTryCatchMessage()
    {
        string? caughtMessage = null;
        try
        {
            throw new InvalidOperationException("Expected message");
        }
        catch (InvalidOperationException ex)
        {
            caughtMessage = ex.Message;
        }

        Assert.Equal("Expected message", caughtMessage);
    }

    private static void TestTryCatchFilterWhen()
    {
        bool caughtWithFilter = false;
        string? caughtMessage = null;
        try
        {
            throw new InvalidOperationException("FilterMatch");
        }
        catch (InvalidOperationException ex) when (ex.Message == "FilterMatch")
        {
            caughtWithFilter = true;
            caughtMessage = ex.Message;
        }

        Assert.True(caughtWithFilter, "Exception filter 'when' should match and catch");
        Assert.Equal("FilterMatch", caughtMessage);
    }

    private static void TestTryCatchFilterWhenFalse()
    {
        bool caughtSpecific = false;
        bool caughtGeneral = false;
        try
        {
            throw new InvalidOperationException("NoMatch");
        }
        catch (InvalidOperationException ex) when (ex.Message == "SomethingElse")
        {
            caughtSpecific = true;
        }
        catch (Exception)
        {
            caughtGeneral = true;
        }

        Assert.True(!caughtSpecific, "Exception filter 'when' should NOT match when condition is false");
        Assert.True(caughtGeneral, "General catch should handle exception when filter doesn't match");
    }

    private static void TestTryFinally()
    {
        bool finallyExecuted = false;
        try
        {
            // No exception
        }
        finally
        {
            finallyExecuted = true;
        }

        Assert.True(finallyExecuted, "Finally block should always execute");
    }

    private static void TestFinallyRunsBeforeOuterCatch()
    {
        // #3318: the finally of the try region an exception leaves runs before the catch that
        // handles it, in the same method
        int step = 0;
        int finallyStep = 0;
        int catchStep = 0;
        int outerFinallyStep = 0;
        try
        {
            try
            {
                throw new InvalidOperationException("Leaves a finally");
            }
            finally
            {
                finallyStep = ++step;
            }
        }
        catch (InvalidOperationException)
        {
            catchStep = ++step;
        }
        finally
        {
            outerFinallyStep = ++step;
        }

        Assert.Equal(1, finallyStep, "The inner finally must run first, as the exception leaves its try region");
        Assert.Equal(2, catchStep, "The catch must run after the inner finally");
        Assert.Equal(3, outerFinallyStep, "The outer finally must run last");
    }

    private static void TestFinallyRunsInUnwoundFrames()
    {
        int step = 0;
        int calleeFinallyStep = 0;
        int callerFinallyStep = 0;
        int catchStep = 0;
        try
        {
            ThrowPastTwoFinallys(ref step, ref callerFinallyStep, ref calleeFinallyStep);
        }
        catch (InvalidOperationException)
        {
            catchStep = ++step;
        }

        Assert.Equal(1, calleeFinallyStep, "The finally of the frame that threw must run first");
        Assert.Equal(2, callerFinallyStep, "The finally of its caller must run next");
        Assert.Equal(3, catchStep, "The catch must run after the finallys of the frames it unwinds");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowPastTwoFinallys(ref int step, ref int callerFinallyStep, ref int calleeFinallyStep)
    {
        try
        {
            ThrowFromTryFinally(ref step, ref calleeFinallyStep);
        }
        finally
        {
            callerFinallyStep = ++step;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowFromTryFinally(ref int step, ref int finallyStep)
    {
        try
        {
            throw new InvalidOperationException("Unwinds a finally");
        }
        finally
        {
            finallyStep = ++step;
        }
    }

    private static void TestFilterRunsBeforeFinally()
    {
        // The first pass picks the handler, running its filter, before the second runs a finally
        int step = 0;
        int filterStep = 0;
        int finallyStep = 0;
        int catchStep = 0;
        try
        {
            ThrowFromTryFinally(ref step, ref finallyStep);
        }
        catch (InvalidOperationException) when (RecordStep(ref step, ref filterStep))
        {
            catchStep = ++step;
        }

        Assert.Equal(1, filterStep, "The filter must run first, in the first pass");
        Assert.Equal(2, finallyStep, "The finally must run next, in the second pass");
        Assert.Equal(3, catchStep, "The catch must run last");
    }

    private static bool RecordStep(ref int step, ref int recorded)
    {
        recorded = ++step;
        return true;
    }

    private static void TestUsingDisposesOnThrow()
    {
        // The shape of InternalCpu.DisableInterruptsScope: a using whose body throws
        DisposeProbe probe = new();
        bool caught = false;
        try
        {
            using (probe)
            {
                throw new InvalidOperationException("Leaves a using");
            }
        }
        catch (InvalidOperationException)
        {
            caught = true;
        }

        Assert.True(probe.Disposed, "A using must dispose its resource when an exception leaves it");
        Assert.True(caught, "The exception must reach the catch after the dispose");
    }

    private static void TestFinallyThrowReplacesException()
    {
        int outerFinallyRuns = 0;
        bool caughtOriginal = false;
        bool caughtReplacement = false;
        try
        {
            try
            {
                try
                {
                    throw new InvalidOperationException("Replaced");
                }
                finally
                {
                    throw new ArgumentException("Replacement");
                }
            }
            finally
            {
                outerFinallyRuns++;
            }
        }
        catch (InvalidOperationException)
        {
            caughtOriginal = true;
        }
        catch (ArgumentException)
        {
            caughtReplacement = true;
        }

        Assert.True(!caughtOriginal, "An exception thrown from a finally must replace the one unwinding it");
        Assert.True(caughtReplacement, "The exception thrown from the finally must be caught");
        Assert.Equal(1, outerFinallyRuns, "The outer finally must run once, for the replacement");
    }

    private static void TestCatchThrowRunsFinallyOnce()
    {
        int finallyRuns = 0;
        bool caughtSecond = false;
        try
        {
            try
            {
                try
                {
                    throw new InvalidOperationException("First");
                }
                finally
                {
                    finallyRuns++;
                }
            }
            catch (InvalidOperationException)
            {
                throw new ArgumentException("Second");
            }
        }
        catch (ArgumentException)
        {
            caughtSecond = true;
        }

        Assert.Equal(1, finallyRuns, "A finally the first exception left must not run again for the one its catch throws");
        Assert.True(caughtSecond, "The exception thrown from the catch must be caught");
    }

    private static void TestFilterAndCatchResume()
    {
        bool filterRan = false;
        bool catchRan = false;
        bool resumed = false;

        try
        {
            throw new Exception("FilterTest");
        }
        catch (Exception) when (RunFilter(ref filterRan))
        {
            catchRan = true;
        }

        resumed = true;

        Assert.True(filterRan, "Filter should have run");
        Assert.True(catchRan, "Catch should have run");
        Assert.True(resumed, "Execution should resume after catch");
    }

    private static void TestTypedClauseSkipsOtherTypes()
    {
        bool caughtByWrongClause = false;
        bool caughtByRightClause = false;
        try
        {
            throw new ArgumentException("Second clause");
        }
        catch (InvalidOperationException)
        {
            caughtByWrongClause = true;
        }
        catch (ArgumentException)
        {
            caughtByRightClause = true;
        }

        Assert.True(!caughtByWrongClause, "A typed clause must not catch an exception of an unrelated type");
        Assert.True(caughtByRightClause, "The clause of the exception's type must catch it");
    }

    private static void TestTypedClauseSkipsToCaller()
    {
        bool caughtInCallee = false;
        bool caughtInCaller = false;
        try
        {
            ThrowPastInvalidOperationCatch(ref caughtInCallee);
        }
        catch (ArgumentException)
        {
            caughtInCaller = true;
        }

        Assert.True(!caughtInCallee, "The callee's clause of another type must let the exception pass");
        Assert.True(caughtInCaller, "The caller's clause of the exception's type must catch it");
    }

    private static void ThrowPastInvalidOperationCatch(ref bool caught)
    {
        try
        {
            throw new ArgumentException("For the caller");
        }
        catch (InvalidOperationException)
        {
            caught = true;
        }
    }

    private static void TestDeepThrow()
    {
        // Far more frames between the throw and its catch than the 64 the dispatcher once walked
        const int Depth = 300;
        int caughtAtDepth = -1;
        try
        {
            Recurse(Depth);
        }
        catch (InvalidOperationException ex)
        {
            caughtAtDepth = int.Parse(ex.Message);
        }

        Assert.Equal(0, caughtAtDepth);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Recurse(int depth)
    {
        if (depth == 0)
        {
            throw new InvalidOperationException("0");
        }

        return Recurse(depth - 1) + 1;
    }

    private static void TestBareCatchThrowsCustom()
    {
        // #3406: the shape of a failed connection, `catch { throw new MyException(...); }`, over and
        // over; the new exception once went back into the catch that threw it
        const int Rounds = 100;
        int caught = 0;
        int codes = 0;
        for (int i = 0; i < Rounds; i++)
        {
            try
            {
                ThrowCustomFromBareCatch(i);
            }
            catch (CodedException ex)
            {
                caught++;
                codes += ex.Code;
            }
        }

        Assert.Equal(Rounds, caught, "The caller must catch the exception each catch throws, once");
        Assert.Equal(Rounds * (Rounds - 1) / 2, codes, "The caught exception must be the one the catch threw");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowCustomFromBareCatch(int code)
    {
        try
        {
            Throw(new InvalidOperationException("Refused"));
        }
        catch
        {
            throw new CodedException(code);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Throw(Exception exception)
    {
        throw exception;
    }

    private static void TestTryCatchInsideCatch()
    {
        // #3406: the clauses of a try written in a catch belong to the frame of the catch's funclet
        string? inlineMessage = null;
        string? calleeMessage = null;
        string? outerMessage = null;
        bool resumed = false;
        try
        {
            Throw(new InvalidOperationException("Outer"));
        }
        catch (InvalidOperationException outer)
        {
            try
            {
                throw new ArgumentException("Inline");
            }
            catch (ArgumentException inner)
            {
                inlineMessage = inner.Message;
            }

            try
            {
                Throw(new ArgumentException("Callee"));
            }
            catch (InvalidOperationException)
            {
                calleeMessage = "Wrong clause";
            }
            catch (ArgumentException inner)
            {
                calleeMessage = inner.Message;
            }

            outerMessage = outer.Message;
        }

        resumed = true;

        Assert.Equal("Inline", inlineMessage, "The try inside the catch must catch what its body throws");
        Assert.Equal("Callee", calleeMessage, "The try inside the catch must catch what its callee throws, by type");
        Assert.Equal("Outer", outerMessage, "The outer catch must go on after the inner one, with its exception");
        Assert.True(resumed, "The method must resume after the outer catch");
    }

    private static void TestTryCatchInsideCatchThenRethrow()
    {
        string? caughtMessage = null;
        bool caughtInner = false;
        try
        {
            try
            {
                Throw(new InvalidOperationException("First"));
            }
            catch (InvalidOperationException)
            {
                try
                {
                    Throw(new ArgumentException("Second"));
                }
                catch (ArgumentException)
                {
                    caughtInner = true;
                }

                throw;
            }
        }
        catch (Exception ex)
        {
            caughtMessage = ex.Message;
        }

        Assert.True(caughtInner, "The try inside the catch must catch the second exception");
        Assert.Equal("First", caughtMessage, "A throw; after it must rethrow the exception of its own catch");
    }

    private static void TestNestedCatchThrowsToEnclosingTry()
    {
        // The enclosing try is inside the outer catch: its clauses are listed between the one whose
        // catch throws and the one whose catch it is in
        int step = 0;
        int innerCatchStep = 0;
        int finallyStep = 0;
        int enclosingCatchStep = 0;
        int outerCatchEndStep = 0;
        try
        {
            Throw(new InvalidOperationException("Outer"));
        }
        catch (InvalidOperationException)
        {
            try
            {
                try
                {
                    Throw(new ArgumentException("Inner"));
                }
                catch (ArgumentException)
                {
                    innerCatchStep = ++step;
                    throw new CodedException(1);
                }
                finally
                {
                    finallyStep = ++step;
                }
            }
            catch (CodedException)
            {
                enclosingCatchStep = ++step;
            }

            outerCatchEndStep = ++step;
        }

        Assert.Equal(1, innerCatchStep, "The inner catch must run first");
        Assert.Equal(2, finallyStep, "Its finally must run as the exception it throws leaves it");
        Assert.Equal(3, enclosingCatchStep, "The try around it, in the same outer catch, must catch that exception");
        Assert.Equal(4, outerCatchEndStep, "The outer catch must then run to its end");
    }

    private static void TestTryCatchInsideCatchNonTrivialFrame()
    {
        // The catching method resumes at the stack pointer of its body, which a stackalloc and
        // arguments passed on the stack move away from its frame pointer
        Assert.Equal(1000 + 1000 + 78 + 45, CatchOverStackAlloc(10),
            "The locals, the stackalloc and the calls after two nested catches must be intact");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int CatchOverStackAlloc(int length)
    {
        Span<int> data = stackalloc int[length];
        for (int i = 0; i < data.Length; i++)
        {
            data[i] = i;
        }

        int total = 0;
        try
        {
            total += SumOrThrow(true, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12);
        }
        catch (InvalidOperationException)
        {
            total += 1000;
            try
            {
                total += SumOrThrow(true, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12);
            }
            catch (InvalidOperationException)
            {
                total += 1000;
            }

            total += SumOrThrow(false, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12);
        }

        for (int i = 0; i < data.Length; i++)
        {
            total += data[i];
        }

        return total;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int SumOrThrow(bool fail, int a, int b, int c, int d, int e, int f, int g, int h, int i, int j, int k, int l)
    {
        if (fail)
        {
            throw new InvalidOperationException("Sum");
        }

        return a + b + c + d + e + f + g + h + i + j + k + l;
    }

    private static void TestTryCatchInsideFinally()
    {
        int normalInner = 0;
        int unwindingInner = 0;
        bool caughtOuter = false;
        try
        {
            normalInner++;
        }
        finally
        {
            try
            {
                Throw(new ArgumentException("Normal path"));
            }
            catch (ArgumentException)
            {
                normalInner++;
            }
        }

        try
        {
            try
            {
                Throw(new InvalidOperationException("Unwinding"));
            }
            finally
            {
                try
                {
                    Throw(new ArgumentException("While unwinding"));
                }
                catch (ArgumentException)
                {
                    unwindingInner++;
                }
            }
        }
        catch (InvalidOperationException)
        {
            caughtOuter = true;
        }

        Assert.Equal(2, normalInner, "The try inside a finally must catch when no exception is in flight");
        Assert.Equal(1, unwindingInner, "The try inside a finally must catch while an exception unwinds it");
        Assert.True(caughtOuter, "The exception that was unwinding must go on to its own catch");
    }

    private static void TestTryFinallyInsideCatch()
    {
        DisposeProbe probe = new();
        bool finallyRan = false;
        bool caught = false;
        try
        {
            try
            {
                Throw(new InvalidOperationException("First"));
            }
            catch (InvalidOperationException)
            {
                using (probe)
                {
                    try
                    {
                        Throw(new ArgumentException("Leaves the catch"));
                    }
                    finally
                    {
                        finallyRan = true;
                    }
                }
            }
        }
        catch (ArgumentException)
        {
            caught = true;
        }

        Assert.True(finallyRan, "A finally inside a catch must run when an exception leaves it");
        Assert.True(probe.Disposed, "A using inside a catch must dispose its resource when an exception leaves it");
        Assert.True(caught, "The exception must reach the outer catch");
    }

    private static void TestCatchThrowsOnEveryLevel()
    {
        // Each catch runs on top of the one it throws to: the dispatcher once kept 64 of them, and
        // the exception a catch past those threw went back into it, for ever
        const int Depth = 100;
        int catches = 0;
        int topLevel = -1;
        try
        {
            CatchAndThrowOnEveryLevel(Depth, ref catches);
        }
        catch (CodedException ex)
        {
            topLevel = ex.Code;
        }

        Assert.Equal(Depth, topLevel, "The caller must catch the exception of the first level");
        Assert.Equal(Depth + 1, catches, "Every level must catch once");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CatchAndThrowOnEveryLevel(int level, ref int catches)
    {
        try
        {
            if (level == 0)
            {
                throw new InvalidOperationException("Bottom");
            }

            CatchAndThrowOnEveryLevel(level - 1, ref catches);
        }
        catch (Exception) when (catches <= 1000)
        {
            catches++;
            throw new CodedException(level);
        }
    }

    private static void TestFilterCatchesItsOwn()
    {
        bool caught = false;
        try
        {
            Throw(new InvalidOperationException("Filtered"));
        }
        catch (InvalidOperationException) when (CatchesItsOwn())
        {
            caught = true;
        }

        Assert.True(caught, "A filter must be able to throw and catch while it decides");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool CatchesItsOwn()
    {
        try
        {
            Throw(new ArgumentException("In the filter"));
        }
        catch (ArgumentException)
        {
            return true;
        }

        return false;
    }

    private static void TestFilterThatThrowsIsFalse()
    {
        string? caughtBy = null;
        try
        {
            Throw(new InvalidOperationException("Filtered"));
        }
        catch (InvalidOperationException) when (ThrowsInsteadOfDeciding())
        {
            caughtBy = "Filtered clause";
        }
        catch (InvalidOperationException ex)
        {
            caughtBy = ex.Message;
        }

        Assert.Equal("Filtered", caughtBy, "A filter an exception escapes must count as false, and the next clause catch");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool ThrowsInsteadOfDeciding()
    {
        Throw(new ArgumentException("Escapes the filter"));
        return true;
    }

    private static void TestStackTraceNamesThrowingCatch()
    {
        // A catch is compiled as a function of its own, whose address has no name: the trace must
        // find its method, and not hold it again for the frame of its body
        int named = 0;
        try
        {
            try
            {
                Throw(new InvalidOperationException("First"));
            }
            catch (InvalidOperationException)
            {
                Throw(new ArgumentException("From the catch"));
            }
        }
        catch (ArgumentException ex)
        {
            foreach (StackFrame frame in new StackTrace(ex).GetFrames())
            {
                if (frame.ToString().Contains(nameof(TestStackTraceNamesThrowingCatch), StringComparison.Ordinal))
                {
                    named++;
                }
            }
        }

        Assert.Equal(1, named, "The stack trace must name the method whose catch throws, once");
    }

    private static void TestStackTraceTextNamesMethods()
    {
        // The text leaves out the methods marked as hidden, a mark StackFrame.ToString() does not read
        string trace = "";
        try
        {
            Throw(new InvalidOperationException("Traced"));
        }
        catch (InvalidOperationException ex)
        {
            trace = ex.StackTrace ?? "";
        }

        Assert.True(trace.Contains($"{nameof(Kernel)}.{nameof(Throw)}(", StringComparison.Ordinal), "The stack trace must name the method that threw");
        Assert.True(trace.Contains(nameof(TestStackTraceTextNamesMethods), StringComparison.Ordinal), "The stack trace must name the method that caught");
    }

    private static void TestNativeImageBaseIsKernelStart()
    {
        // __kernel_start in the linker scripts of both architectures
        const ulong KernelStart = 0xFFFF_FFFF_8000_0000;

        StackFrame frame = new StackTrace(false).GetFrame(0)!;
        ulong imageBase = (ulong)StackFrameExtensions.GetNativeImageBase(frame);

        Assert.True(imageBase == KernelStart, $"The image base must be the start of the kernel, not 0x{imageBase:X16}");
    }

    private static bool RunFilter(ref bool flag)
    {
        flag = true;
        return true;
    }

    private static void TestTryCatchConsoleWriteLineExMessage()
    {
        const string expectedMessage = "hello world!";
        string? caughtMessage = null;
        bool consoleWriteLineReturned = false;
        bool resumedAfterCatch = false;

        try
        {
            throw new Exception(expectedMessage);
        }
        catch (Exception ex)
        {
            caughtMessage = ex.Message;
            Console.WriteLine(ex.Message);
            consoleWriteLineReturned = true;
        }

        resumedAfterCatch = true;

        Assert.Equal(expectedMessage, caughtMessage);
        Assert.True(consoleWriteLineReturned,
            "Console.WriteLine(ex.Message) inside a catch must return without page-faulting");
        Assert.True(resumedAfterCatch,
            "Execution must resume after the catch funclet exits");
    }
}

// ==================== Helper Types ====================

internal struct TestPoint : ITestPoint
{
    public int X;
    public int Y;
    public readonly int Value => X + Y;
}

internal interface ITestPoint
{
    int Value { get; }
}

internal class Animal
{
}

internal class Dog : Animal
{
}

internal interface IFlyable
{
    void Fly();
}

internal class Bird : Animal, IFlyable
{
    public void Fly()
    {
    }
}

internal interface IProducer<out T>
{
    T Produce();
}

internal interface IConsumer<in T>
{
    void Consume(T item);
}

internal class DogProducer : IProducer<Dog>
{
    public Dog Produce() => new Dog();
}

internal class AnimalConsumer : IConsumer<Animal>
{
    public void Consume(Animal item)
    {
    }
}
