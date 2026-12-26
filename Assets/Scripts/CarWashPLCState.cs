using System;

namespace CarWashTwin
{
    public enum WashStep
    {
        S0_Standby = 0,
        S1_PreWashRight = 1,
        S2_PreWashLeft = 2,
        S3_DetergentRight = 3,
        S4_DetergentLeft = 4,
        S5_ScrubRightMove = 5,
        S6_ScrubRightDwell = 6,
        S7_ScrubLeftMove = 7,
        S8_ScrubLeftDwell = 8,
        S9_DryRight = 9,
        S10_DryLeft = 10,
        S12_Complete = 12
    }

    public enum FaultKind
    {
        None = 0,
        EStop = 1,
        MotorOverload = 2,
        VfdFault = 3,
        TravelTimeout30s = 4
    }

    [Serializable]
    public struct CarWashSnapshot
    {
        public WashStep Step;
        public string StepCode;
        public string StepTitle;
        public string StepDetail;

        // Inputs (%I)
        public bool DI_Start;
        public bool DI_Stop;
        public bool DI_EStop_NC;     // true = healthy (NC closed)
        public bool DI_HomeRst;
        public bool DI_AutoMode;     // true = Auto (SA1)
        public bool DI_LimitL;       // SQ1
        public bool DI_LimitR;       // SQ2
        public bool DI_CarPresent;   // B1
        public bool DI_Overload_NC;  // true = healthy (NC closed)
        public bool DI_VfdFault_NC;  // true = healthy (NC closed)

        // Internal markers (%M)
        public bool Home_Ready;      // %M0.0
        public bool Auto_Run;        // %M0.1
        public bool Homing_Active;   // %M0.2
        public bool Safety_OK;       // %M0.3
        public bool Fault_Latch;     // %M0.4
        public FaultKind ActiveFault;

        // Physical outputs after FC70 interlock (%Q)
        public bool DO_VfdEnable;    // %Q0.0
        public bool DO_MoveRight;    // %Q0.1
        public bool DO_MoveLeft;     // %Q0.2
        public bool DO_BrushRun;     // %Q0.3
        public bool DO_BlowerRun;    // %Q0.4
        public bool DO_WaterPump;    // %Q0.5
        public bool DO_StartLamp;    // %Q0.6 (HL1)
        public bool DO_DetSpray;     // %Q0.7
        public bool DO_HomeLamp;     // %Q1.0 (HL2)
        public bool DO_AlarmLamp;    // %Q8.0 (HL3)

        // Kinematics & Process Telemetry
        public float GantryNorm;     // 0.0 = SQ1 (Left Home), 1.0 = SQ2 (Right Limit)
        public float GantryVelNorm;  // signed normalized velocity (-1..+1)
        public float CycleTimeSec;
        public float StepTimerSec;
        public float WatchdogSec;
        public int ScrubDwellCount;  // 0..2 per direction
        public int DryCycleCount;    // 0..2 passes
        public int TotalWashedCars;
        public float TimeScale;
        public float CarWetness;     // 0..1
        public float CarFoam;        // 0..1
        public float CarCleanliness; // 0..1
        public bool JamFaultInjected;
    }
}
