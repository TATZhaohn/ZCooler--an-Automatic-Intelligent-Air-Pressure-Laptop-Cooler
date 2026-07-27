#include <Adafruit_NeoPixel.h>
#include <BluetoothSerial.h>
#include <Arduino.h>
#include "driver/gpio.h"
// 蓝牙设置
BluetoothSerial SerialBT;
bool wasConnected = false;
unsigned long connectionTime = 0;
const unsigned long connectionDelay = 500; // 连接后等待500ms
bool syncEnabled = true; // 同步开关

// 硬件引脚定义
#define ENCODER_CLK 26
#define ENCODER_DT  27
#define FANSWITCH  32
#define TOTALSWITCH  25
#define RGBSWITCH  33
#define PIN  14
#define PWM_Pin  12
#define NUMPIXELS  48

// 状态变量
short int red[384], green[384], blue[384];
short int gap = 384 / NUMPIXELS;
short int c = 0;

Adafruit_NeoPixel rgbled = Adafruit_NeoPixel(NUMPIXELS, PIN, NEO_GRB + NEO_KHZ800);

// 编码器变量
bool newClk = HIGH;
bool lastClk = HIGH;
volatile bool encoderChanged = false;
volatile int encoderDirection = 0; // 1: 顺时针, -1: 逆时针

// 按钮状态
bool readfanbuttonState = 0;
uint8_t fanMode = 1; // 风扇模式 0-4
bool readtotalbuttonState = 0;
uint8_t masterSwitch = 1; // 总开关 0-1
bool readledbuttonState = 0;
uint8_t lightMode = 1; // 灯光模式 0-4

// PWM控制
int pwmValue = 0;
int NextpwmValue=0;
int smoothchange=0;
short int fanSpeed = 100; // 风扇转速(对应0-200%)
uint8_t LEDC_PWM_Channel = 4;
int Base_freq_PWM = 1000;
uint8_t Freq_resolution_PWM = 8;

// 颜色设置
uint8_t colorR = 0, colorG = 0, colorB = 200, colorW = 200;

// 温度相关
float cpuTemperature = 0.0;
unsigned long lastTempUpdate = 0;
const unsigned long tempUpdateInterval = 2500; // 2.5秒更新一次

// 风扇曲线 (55℃-90℃，间隔5℃)
uint8_t fanCurve[8] = {10, 15, 20, 25, 30, 50, 80, 90}; // 默认曲线

// 灯光渐变相关
unsigned long lastColorUpdate = 0;
const unsigned long colorTransitionTime = 10; // 颜色渐变时间
uint8_t targetR = 0, targetG = 0, targetB = 200;
uint8_t currentR = 0, currentG = 0, currentB = 200;

// 数据包解析状态
enum ParseState { WAIT_FOR_HEADER, READING_DATA };
ParseState parseState = WAIT_FOR_HEADER;
String receivedHeader = "";
String receivedData = "";

void IRAM_ATTR encoderISR();

void setup() {
  // 初始化PWM
  pinMode(PWM_Pin, OUTPUT);
  digitalWrite(PWM_Pin, LOW);        // 先设置为低电平
// 启用引脚内部下拉电阻（IDF5.1标准API，替代废弃gpio_pulldown_en）
gpio_set_pull_mode((gpio_num_t)PWM_Pin, GPIO_PULLDOWN_ONLY);
// 新版LEDC统一绑定函数，替代旧ledcSetup + ledcAttachPin两行
ledcAttach(PWM_Pin, Base_freq_PWM, Freq_resolution_PWM);
  ledcWrite(LEDC_PWM_Channel, 0);

  Serial.begin(115200);
  SerialBT.begin("ZCooler");
  Serial.println("ZCooler Started");

  // 初始化颜色数组
  for (uint8_t i = 0; i < 128; i++) {
    red[i] = 255 - (i * 2);
    green[i] = i * 2;
    blue[i] = 0;
  }
  for (uint8_t i = 0; i < 128; i++) {
    red[i + 128] = 0;
    green[i + 128] = 255 - (i * 2);
    blue[i + 128] = i * 2;
  }
  for (uint8_t i = 0; i < 128; i++) {
    red[i + 256] = i * 2;
    green[i + 256] = 0;
    blue[i + 256] = 255 - (i * 2);
  }

  // 初始化引脚
  pinMode(ENCODER_CLK, INPUT);
  pinMode(ENCODER_DT, INPUT);
  pinMode(FANSWITCH, INPUT);
  pinMode(TOTALSWITCH, INPUT);
  pinMode(RGBSWITCH, INPUT);

  delay(2000);
  rgbled.begin();
  rgbled.setBrightness(100); 

  // 设置编码器中断
  attachInterrupt(digitalPinToInterrupt(ENCODER_CLK), encoderISR, FALLING);
  
  // 初始状态
  updateFanSpeed();
}

void IRAM_ATTR encoderISR() {
    if (fanMode != 0 && fanMode != 4) {
      if (digitalRead(ENCODER_DT) != digitalRead(ENCODER_CLK)) {
        encoderDirection = -1;
      } else {
        encoderDirection = 1;
      }
      encoderChanged = true;
    }
}

void loop() {
  // 处理蓝牙连接状态
  handleBluetoothConnection();
  
  // 处理蓝牙数据接收
  receiveBluetoothData();
  
  // 处理编码器变化
  if (encoderChanged) {
    if(encoderDirection == -1){
      fanSpeed = max(fanSpeed - 2, 0);
    }
    else{
      fanSpeed = min(fanSpeed + 2, 200);
    }
    sendStatusData();
    encoderChanged = false;
  }
  
  // 处理按钮
  handleButtons();
  
  // 更新风扇速度（基于模式和温度）
  updateFanSpeed();
  
  // 处理灯光效果
  handleLights();
  
  delay(1);
}

void handleBluetoothConnection() {
  bool isConnected = SerialBT.hasClient();
  
  if (isConnected && !wasConnected) {
    Serial.println("Bluetooth connected!");
    connectionTime = millis(); // 记录连接时间
    wasConnected = true;
    if (syncEnabled) {
      masterSwitch = 1;
    }
  }

  if (!isConnected && wasConnected) {
    Serial.println("Bluetooth disconnected!");
    wasConnected = false;
    if (syncEnabled) {
      masterSwitch = 0;
    }
  }

  if (isConnected && wasConnected && millis() - connectionTime >= connectionDelay) {
    // 只发送一次，避免重复发送
    if (connectionTime != 0) {
      Serial.println("Sending test data after connection...");
      sendStatusData();
      connectionTime = 0; // 重置连接时间，避免重复发送
    }
  }
}

void receiveBluetoothData() {
  while (SerialBT.available()) {
    char c = SerialBT.read();
    
    switch (parseState) {
      case WAIT_FOR_HEADER:
        receivedHeader += c;
        if (receivedHeader.length() == 4) {
          if (receivedHeader == "TATZ") {
            parseState = READING_DATA;
            receivedData = "";
          } else if (receivedHeader == "0921") {
            parseState = READING_DATA;
            receivedData = "";
          } else {
            receivedHeader = receivedHeader.substring(1); // 滑动窗口
          }
        }
        break;
        
      case READING_DATA:
        if (receivedHeader == "TATZ") {
          receivedData += c;
          if (receivedData.length() == 3) {
            handleTemperatureData(receivedData);
            parseState = WAIT_FOR_HEADER;
            receivedHeader = "";
          }
        } else if (receivedHeader == "0921") {
          receivedData += c;
          if (receivedData.length() == 40) { // 1+1+1+3+24+1+3+3+3
            handleSettingsData(receivedData);
            parseState = WAIT_FOR_HEADER;
            receivedHeader = "";
          }
        }
        break;
    }
  }
}

void handleTemperatureData(String data) {
  cpuTemperature = data.toFloat() / 10.0;
  lastTempUpdate = millis();
}

void handleSettingsData(String data) {
  // 解析设置数据
  syncEnabled = data.substring(0, 1).toInt();
  masterSwitch = data.substring(1, 2).toInt();
  fanMode = data.substring(2, 3).toInt();
  fanSpeed = data.substring(3, 6).toInt();
  
  // 解析风扇曲线
  for (int i = 0; i < 8; i++) {
    fanCurve[i] = data.substring(6 + i * 3, 9 + i * 3).toInt();
  }
  
  lightMode = data.substring(30, 31).toInt();
  colorR = data.substring(31, 34).toInt();
  colorG = data.substring(34, 37).toInt();
  colorB = data.substring(37, 40).toInt();
  
  // 设置目标颜色用于渐变
  targetR = colorR;
  targetG = colorG;
  targetB = colorB;
  
  Serial.println(data);
  Serial.println(fanSpeed);
}

void handleButtons() {
  // 风扇模式按钮
  readfanbuttonState = digitalRead(FANSWITCH);
  if (readfanbuttonState == LOW) {
    fanMode = (fanMode + 1) % 5;
    sendStatusData();
    delay(50);
    while (digitalRead(FANSWITCH) == LOW) delay(30);
  }

  // 总开关按钮
  readtotalbuttonState = digitalRead(TOTALSWITCH);
  if (readtotalbuttonState == LOW) {
    masterSwitch = !masterSwitch;
    sendStatusData();
    delay(50);
    while (digitalRead(TOTALSWITCH) == LOW) delay(30);
  }

  // 灯光模式按钮
  readledbuttonState = digitalRead(RGBSWITCH);
  if (readledbuttonState == LOW) {
    lightMode = (lightMode + 1) % 5;
    sendStatusData();
    delay(50);
    while (digitalRead(RGBSWITCH) == LOW) delay(30);
  }
}

void updateFanSpeed() {
  if (masterSwitch == 0) {
    ledcWrite(LEDC_PWM_Channel, 0);
    return;
  }

  switch (fanMode) {
    case 0: // 自动模式
      if (cpuTemperature > 55) {
        int curveIndex = constrain((int)(cpuTemperature - 55) / 5, 0, 7);
        NextpwmValue = map(fanCurve[curveIndex], 0, 100, 0, 255);
      }
      else{
        NextpwmValue= map(fanCurve[0], 0, 100, 0, 255);
      }
      break;
      
    case 1: // 安静模式
      NextpwmValue = 38 * fanSpeed / 100; // 15% of 255
      break;
      
    case 2: // 性能模式
      NextpwmValue = 92 * fanSpeed / 100; // 36% of 255
      break;
      
    case 3: // 狂暴模式
      NextpwmValue = 128 * fanSpeed / 100; // 50% of 255
      break;

    case 4: // 关闭
      NextpwmValue = 0;
      break;
      
    default: // 关闭
      NextpwmValue = 0;
      break;
  }
  if(smoothchange==0){
    if (pwmValue < NextpwmValue) {
      pwmValue = min(pwmValue + 1, NextpwmValue);
    } else if (pwmValue > NextpwmValue) {
      pwmValue = max(pwmValue - 1, NextpwmValue);
    }
  }
  smoothchange=(smoothchange+1)%10;
  pwmValue = min(pwmValue, 255);
  pwmValue = max(pwmValue, 0);
  ledcWrite(LEDC_PWM_Channel, pwmValue);
}

void handleLights() {
  if (masterSwitch == 0 || lightMode == 4) {
    rgbled.clear();
    rgbled.show();
    return;
  }

  switch (lightMode) {
    case 0: // RGB循环
      handleRainbowCycle();
      break;
      
    case 1: // RGB流水灯
      handleRainbowFlow();
      break;
      
    case 2: // 温度颜色
      handleTemperatureColor();
      break;
      
    case 3: // 单色常亮
      handleSolidColor();
      break;
  }
}

void handleRainbowCycle() {
  static short int j = 0;
  for (uint8_t i = 0; i < NUMPIXELS; i += 2) {
    rgbled.setPixelColor(i, red[j], green[j], blue[j]);
  }
  rgbled.show();
  j = (j + 1) % 384;
  delay(20);
}

void handleRainbowFlow() {
  static short int j = 0;
  for (uint8_t i = 0; i < NUMPIXELS; i += 2) {
    c = (i * gap + j) % 384;
    rgbled.setPixelColor(i, red[c], green[c], blue[c]);
  }
  rgbled.show();
  j = (j + 1) % 384;
  delay(20);
}

void handleTemperatureColor() {
  // 颜色渐变
  if (millis() - lastColorUpdate > colorTransitionTime) {
    lastColorUpdate = millis();
    
    // 缓慢渐变到目标颜色
    if (currentR != targetR) currentR += (currentR < targetR) ? 1 : -1;
    if (currentG != targetG) currentG += (currentG < targetG) ? 1 : -1;
    if (currentB != targetB) currentB += (currentB < targetB) ? 1 : -1;
    
    // 根据温度设置目标颜色
    if (cpuTemperature > 0) {
      if (cpuTemperature < 50) {
        targetR = 0; targetG = 100; targetB = 255; // 蓝色
      } else if (cpuTemperature < 65) {
        targetR = 100; targetG = 255; targetB = 0; // 黄色
      } else if (cpuTemperature < 80) {
        targetR = 255; targetG = 165; targetB = 0; // 橙色
      } else {
        targetR = 255; targetG = 0; targetB = 0; // 红色
      }
    }
    
    for (uint8_t i = 0; i < NUMPIXELS; i += 2) {
      rgbled.setPixelColor(i, currentR, currentG, currentB);
    }
    rgbled.show();
  }
}

void handleSolidColor() {
  for (uint8_t i = 0; i < NUMPIXELS; i += 2) {
    rgbled.setPixelColor(i, colorR, colorG, colorB);
  }
  rgbled.show();
}

void sendStatusData() {
  if (!SerialBT.hasClient()) return;
  
  String dataPacket = "921";
  dataPacket += String(masterSwitch);
  dataPacket += String(fanMode);
  
  if (fanSpeed < 10) {
    dataPacket += "00" + String(fanSpeed);
  } else if (fanSpeed < 100) {
    dataPacket += "0" + String(fanSpeed);
  } else {
    dataPacket += String(fanSpeed);
  }
  
  dataPacket += String(lightMode);
  
  SerialBT.println(dataPacket);
  Serial.print("Sent: ");
  Serial.println(dataPacket);
}