# Probe: Funktionseintritte mit virtueller Zeit (nur Diagnose)
import auswertung as A
NAMEN = ['Reset_Handler','reset_by_watchdog','handle_watchdog_trigger','HAL_WWDG_EarlyWakeupCallback','write_crash_dump',
 '_ZL13wait_for_cardv','_Z20uSD_handler_runnablePv','HAL_SD_Init','HAL_SD_DeInit','HAL_SD_InitCard','disk_initialize','SD_initialize',
 'f_mount','f_stat','f_unlink','vTaskSuspend','secure_crash_report','_Z16secure_crash_reportb','_Z22write_pending_crash_reportv','_Z21crash_report_pendingv',
 '_Z26jump_to_pending_flash_update_if_anyv','_Z17reset_by_watchdogPKc','_Z16write_crash_dumpb','_Z19write_reboot_reportPKcR3FIL','SDIO_IRQHandler','HAL_SD_IRQHandler','SDMMC_CmdStopTransfer','SDMMC_CmdReadMultiBlock','SDMMC_CmdReadSingleBlock']
_n = {}
def installieren(monitor):
    A.symbole()
    cpu = monitor.Machine["sysbus.cpu"]
    for name in NAMEN:
        if name in A._sym:
            cpu.AddHook(A._sym[name] & ~1, _h(monitor, name))
        else:
            print("PROBE_KEIN_SYMBOL " + name)
def _h(monitor, name):
    def f(pc, size):
        _n[name] = _n.get(name, 0) + 1
        if name == 'Reset_Handler' and _n[name] == 2: pass
        if _n[name] > 400 and name not in ('Reset_Handler','_Z17reset_by_watchdogPKc','_Z16write_crash_dumpb'): return
        if name in ('SDIO_IRQHandler','HAL_SD_IRQHandler','SDMMC_CmdReadSingleBlock','SDMMC_CmdReadMultiBlock','SDMMC_CmdStopTransfer') and not (_n.get('Reset_Handler',0) == 2): return
        cpu = monitor.Machine["sysbus.cpu"]; bus = monitor.Machine.SystemBus
        t = monitor.Machine.LocalTimeSource.ElapsedVirtualTime.TotalSeconds
        tcb = bus.ReadDoubleWord(A._sym['pxCurrentTCB'])
        try:
            nm = ''.join(chr(bus.ReadByte(tcb + 0x34 + i)) for i in range(8)).split('\x00')[0]
        except Exception:
            nm = '?'
        extra = ""
        try:
            if name == '_Z17reset_by_watchdogPKc':
                a = _v(cpu.GetRegister(0)); extra = " GRUND=" + ''.join(chr(bus.ReadByte(a+i)) for i in range(40)).split('\x00')[0]
            if name in ('_Z16write_crash_dumpb', '_Z19write_reboot_reportPKcR3FIL', 'SDIO_IRQHandler', 'SDMMC_CmdReadMultiBlock', 'SDMMC_CmdStopTransfer'):
                extra = " STA=0x%X user_initiated?r0=%d" % (bus.ReadDoubleWord(0x40012C34), _v(cpu.GetRegister(0)))
            if name == 'handle_watchdog_trigger':
                ring_zeigen(monitor)
                psp = _v(cpu.PSPCURR)
                extra = " PSP=0x%X stacked_pc=0x%X stacked_lr=0x%X" % (psp, bus.ReadDoubleWord(psp + 0x18), bus.ReadDoubleWord(psp + 0x14))
                extra += " TCBraw=" + ' '.join('%08X' % bus.ReadDoubleWord(tcb + 4*i) for i in range(0, 24))
                extra += " ASCII=" + ''.join((chr(bus.ReadByte(tcb + i)) if 32 <= bus.ReadByte(tcb + i) < 127 else '.') for i in range(0, 120))
                import bisect
                srt = sorted((v, k) for k, v in A._sym.items())
                keys = [v for v, k in srt]
                walk = []
                for i in range(0, 400):
                    w = bus.ReadDoubleWord(psp + 4*i)
                    if 0x08000000 <= w < 0x08060000 and (w & 1):
                        j = bisect.bisect(keys, w) - 1
                        walk.append("%s+0x%X" % (srt[j][1], w - srt[j][0]))
                extra += " WALK=" + " < ".join(walk)
                # Name: druckbare Folge >=4 Zeichen im TCB
                txt = ''.join((chr(bus.ReadByte(tcb + i)) if 32 <= bus.ReadByte(tcb + i) < 127 else '\x00') for i in range(0, 200))
                extra += " NAMEN=" + '|'.join(x for x in txt.split('\x00') if len(x) >= 3)
            if name == '_Z16write_crash_dumpb':
                cf = bus.ReadDoubleWord(A._sym['crashfile']); extra += " crashfile=" + ''.join(chr(bus.ReadByte(cf+i)) for i in range(12)).split('\x00')[0] if cf else " crashfile=0"
                ur = bus.ReadDoubleWord(A._sym['user_reset_reason']); extra += " reason=" + (''.join(chr(bus.ReadByte(ur+i)) for i in range(40)).split('\x00')[0] if ur else "-")
        except Exception as e:
            extra += " (extra? %s)" % e
        print("TRACE vt=%.3f %s #%d LR=0x%X tcb=0x%X tk=%d%s" % (t, name, _n[name], cpu.LR.RawValue, tcb, bus.ReadDoubleWord(A._sym['xTickCount']), extra))
    return f

def ewi(monitor):
    A.symbole()
    cpu = monitor.Machine["sysbus.cpu"]; bus = monitor.Machine.SystemBus
    def f(pc, size):
        _n['ewi'] = _n.get('ewi', 0) + 1
        if _n['ewi'] not in (2, 20, 21, 22): return
        t = monitor.Machine.LocalTimeSource.ElapsedVirtualTime.TotalSeconds
        info = []
        for r in ('SP', 'LR', 'PC'):
            try: info.append("%s=0x%X" % (r, getattr(cpu, r).RawValue))
            except Exception as e: info.append("%s=?" % r)
        for r in ('PSP', 'MSP', 'BASEPRI', 'PRIMASK', 'FAULTMASK', 'CONTROL', 'XPSR'):
            try: info.append("%s=0x%X" % (r, cpu.GetRegister(r) if False else getattr(cpu, r).RawValue))
            except Exception as e: info.append("%s=?" % r)
        try:
            psp = _v(cpu.PSPCURR); bp = _v(cpu.BasePri); ctl = _v(cpu.Control)
            info.append("PSPCURR=0x%X BasePri=0x%X Control=0x%X xPSR=0x%X" % (psp, bp, ctl, _v(cpu.XProgramStatusRegister)))
            info.append("task_stacked_pc=0x%X task_stacked_lr=0x%X task_r0=0x%X" % (bus.ReadDoubleWord(psp + 0x18), bus.ReadDoubleWord(psp + 0x14), bus.ReadDoubleWord(psp)))
        except Exception as e:
            info.append("psp?%s" % e)
        lr = cpu.LR.RawValue
        sp = cpu.SP.RawValue
        try:
            pass
        except Exception as e:
            info.append("stack?%s" % e)
        sys_ = ["SYST_CSR=0x%X" % bus.ReadDoubleWord(0xE000E010), "ICSR=0x%X" % bus.ReadDoubleWord(0xE000ED04),
                "SHPR3=0x%X" % bus.ReadDoubleWord(0xE000ED20), "NVIC_ISPR0=0x%X" % bus.ReadDoubleWord(0xE000E200),
                "NVIC_IABR0=0x%X" % bus.ReadDoubleWord(0xE000E300), "NVIC_IABR1=0x%X" % bus.ReadDoubleWord(0xE000E304)]
        print("EWI vt=%.3f #%d %s %s" % (t, _n['ewi'], " ".join(info), " ".join(sys_)))
    cpu.AddHook(A._sym['HAL_WWDG_EarlyWakeupCallback'] & ~1, f)

def _v(x):
    try: return int(x.RawValue)
    except Exception: return int(x)

# Ring der letzten Task-Wechsel und WWDG-Refreshes
_ring = []
def ring_installieren(monitor):
    A.symbole()
    cpu = monitor.Machine["sysbus.cpu"]; bus = monitor.Machine.SystemBus
    ts = monitor.Machine.LocalTimeSource
    def sw(pc, size):
        _ring.append(('S', ts.ElapsedVirtualTime.TotalMilliseconds, bus.ReadDoubleWord(A._sym['pxCurrentTCB'])))
        if len(_ring) > 400: del _ring[:100]
    def rf(pc, size):
        _ring.append(('R', ts.ElapsedVirtualTime.TotalMilliseconds, bus.ReadDoubleWord(0x40002C00) & 0x7f))
        if len(_ring) > 400: del _ring[:100]
    cpu.AddHook(A._sym['vTaskSwitchContext'] & ~1, sw)
    cpu.AddHook(A._sym['HAL_WWDG_Refresh'] & ~1, rf)
def ring_zeigen(monitor, n=70):
    print("RING " + " ".join("%s%.1f:%X" % (k, t, v) for k, t, v in _ring[-n:]))
