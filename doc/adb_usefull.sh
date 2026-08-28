adb pull /storage/emulated/0/Android/data/com.dcz.dmfilemanager/files/logs/dmfilemanager.log

adb pull /storage/emulated/0/Android/data/com.dcz.dmfilemanager/files/settings/settings.json
adb push settings.json /storage/emulated/0/Android/data/com.dcz.dmfilemanager/files/settings
adb shell chmod 744 /storage/emulated/0/Android/data/com.dcz.dmfilemanager/files/settings/settings.json
adb shell ls -lart /storage/emulated/0/Android/data/com.dcz.dmfilemanager/files/settings/settings.json

adb shell ls /storage/emulated/0/Android/data/com.dcz.dmfilemanager/files



C:\Users\Jean\AppData\Roaming\Windsurf\User
