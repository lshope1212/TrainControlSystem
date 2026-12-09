# Track Controller HW - Lab 10

C# MSTest tests for movement authority, equipment interlocks, maintenance, feedback freshness, authority handoff, PLC evaluation, and runtime communication.

From the repository root:

```powershell
dotnet test tests/TrackController.Tests/TrackController.Tests.csproj --filter "TestCategory=Lab10" --logger "console;verbosity=normal"
```

In Visual Studio, build the solution and select the Lab10 category in Test Explorer.

The tests use the existing controller libraries and wayside.plc. TrackControllerTestFixture supplies a fresh hardware-mode controller, controlled feedback, and a test clock. The demo route uses 100 m blocks. Runtime tests use the Pi server and client over loopback; they do not test physical GPIO or an attached Raspberry Pi.

The suite contains 44 test methods and 66 cases, including data rows. Application code is unchanged.
