#!/bin/bash
set +e
mkdir -p res
adb install -r app/build/outputs/apk/debug/*.apk
adb shell pm clear com.totalcamfinder.app
adb logcat -c
adb shell am start -n com.totalcamfinder.app/com.lutonsec.camfinder.MainActivity --es lang en
sleep 12
adb shell uiautomator dump /sdcard/ui.xml >/dev/null; adb pull /sdcard/ui.xml res/ui-start.xml >/dev/null
xy=$(python3 - <<'PY'
import re
x=open('res/ui-start.xml',encoding='utf-8').read()
for m in re.finditer(r'text="([^"]*)"[^>]*bounds="\[(\d+),(\d+)\]\[(\d+),(\d+)\]"',x):
    if m.group(1).strip().upper() in ('FIND','FIND CAMERAS'):
        print((int(m.group(2))+int(m.group(4)))//2,(int(m.group(3))+int(m.group(5)))//2); break
PY
)
echo "find at $xy"
adb shell input tap $xy
sleep 90
adb shell screencap -p /sdcard/s.png; adb pull /sdcard/s.png res/after-scan.png >/dev/null
adb shell uiautomator dump /sdcard/ui.xml >/dev/null; adb pull /sdcard/ui.xml res/ui-after.xml >/dev/null
adb logcat -d > res/logcat.txt
grep -c "FATAL EXCEPTION" res/logcat.txt > res/fatal.txt
grep -A30 "FATAL EXCEPTION" res/logcat.txt | head -60 >> res/fatal.txt
exit 0
