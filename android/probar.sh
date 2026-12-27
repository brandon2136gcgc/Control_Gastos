#!/bin/bash
# Instala la app y su prueba en el emulador, la ejecuta y deja capturas y registros en salida/
P=io.github.brandon2136gcgc.controlgastos
mkdir -p salida
adb install -r android/app/build/outputs/apk/debug/app-debug.apk || exit 1
adb install -r android/app/build/outputs/apk/androidTest/debug/app-debug-androidTest.apk || exit 1
adb logcat -c
timeout 240 adb shell am instrument -w $P.test/androidx.test.runner.AndroidJUnitRunner | tee salida/prueba.txt
adb logcat -d -t 1500 "*:W" > salida/logcat.txt
adb exec-out screencap -p > salida/ultima-pantalla.png
for f in $(adb shell run-as $P ls files | tr -d '\r'); do
  case $f in *.png|final.*) adb exec-out run-as $P cat files/$f > salida/$f;; esac
done
grep -q "OK (1 test)" salida/prueba.txt
