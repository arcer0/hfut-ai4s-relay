'use strict';
importScripts('pair.js','bridge.js');
const alarmName='hfut-local-reconnect';
async function startBridge(){
  connect();
  if(!(await chrome.alarms.get(alarmName))){
    await chrome.alarms.create(alarmName,{periodInMinutes:0.5});
  }
}
chrome.alarms.onAlarm.addListener(a=>{if(a.name===alarmName)connect()});
chrome.runtime.onStartup.addListener(startBridge);
chrome.runtime.onInstalled.addListener(startBridge);
chrome.action.onClicked.addListener(startBridge);
startBridge();
