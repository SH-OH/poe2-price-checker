# Third-party notices

## Sidekick (MIT License)

`src/Poe2PriceChecker.Core/Pricing/ItemClasses.cs` 의 아이템 종류 이름과 거래소 분류 id 대응표는
[Sidekick](https://github.com/Sidekick-Poe/Sidekick)의 자료를 바탕으로 만들었다.
거래소 API 주소와 요청 형식을 파악할 때 Sidekick과 [Exiled Exchange 2](https://github.com/Kvan7/Exiled-Exchange-2)(MIT)의 코드를 참고했다.

```
MIT License

Copyright (c) 2020 Dominique Alexandre

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## 디자인과 데이터

- 화면 색(어두운 돌색 바탕, 보라색 강조)과 아이템 희귀도 색은 Sidekick의 화면을 참고해 정했다. Sidekick의 코드나 그림 파일은 가져오지 않았다.
- 앱 아이콘은 이 저장소의 `tools/make_icon.py` 로 직접 그렸다.
- 해외 서버 시세와 화폐 아이콘은 [poe.ninja](https://poe.ninja)에서 실행 중에 받아 쓴다(파일로 함께 배포하지 않는다). 아이템 그림의 권리는 Grinding Gear Games에 있다.

## Microsoft Edge WebView2 SDK

카카오 서버 "게임 실행"에서 공식 사이트를 프로그램 안에 띄우는 데 [Microsoft.Web.WebView2](https://www.nuget.org/packages/Microsoft.Web.WebView2) 패키지를 쓴다.

```
Copyright (C) Microsoft Corporation. All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are
met:

   * Redistributions of source code must retain the above copyright
notice, this list of conditions and the following disclaimer.
   * Redistributions in binary form must reproduce the above
copyright notice, this list of conditions and the following disclaimer
in the documentation and/or other materials provided with the
distribution.
   * The name of Microsoft Corporation, or the names of its contributors 
may not be used to endorse or promote products derived from this
software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS
"AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT
LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR
A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT
OWNER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL,
SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT
LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE,
DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY
THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

## 카카오 게임 실행 방식 조사

카카오게임즈 POE2 홈페이지의 GAME START 동작(`.btn_start`, `kgPoe.launch('poe2')`, 첫 방문 안내창, 카카오게임즈 스타터 주소 형식)은
[POE2-unofficial-launcher](https://github.com/NERDHEAD-lab/POE2-unofficial-launcher)(AGPL-3.0)의 공개 조사 기록에서 확인했다. v1.3.3의 자동 로그인 버튼(게임 시작 창의 로그인 확인, 카카오게임즈 회원 로그인 버튼, 카카오 간편 로그인 계정 목록)의 페이지 구조와 문구도 같은 프로젝트에서 확인했다. 그 프로젝트의 코드는 가져오지 않았고, 사실 정보만 참고해 이 저장소에서 새로 작성했다.

## 국지 옵션 번호

무기·방어구 국지 옵션의 거래소 번호 8개(`TradeCatalog.KnownLocalStats`)는 공개 도구 Xiletrade(https://github.com/maxensas/xiletrade)의 POE2 옵션 목록에서 확인했다. 거래소 자료의 사실만 옮겼고 코드는 가져오지 않았다. 거래소 문구 끝 꼬리표("(Local)" 등)를 떼어 맞추는 방식은 scalpel(https://github.com/scalpelpoe/scalpel)의 설명을 참고해 새로 작성했다.

## 패시브 트리와 빌드 가이드

- 패시브 트리의 칸 위치와 이음줄(`data/passive-tree.json`)은 Grinding Gear Games가 만든 게임 자료다. [PathOfBuilding-PoE2](https://github.com/PathOfBuildingCommunity/PathOfBuilding-PoE2)(MIT, Copyright (c) 2016 David Gowor)가 정리한 1.0.0 트리에서 칸 번호, 위치, 종류, 이음줄만 옮겼다. MIT 허가 조건은 위 Sidekick 절에 적힌 것과 같다.
- 칸의 이름과 효과(`data/passive-text.json`)도 게임 자료다. 영어는 같은 트리에서, 한국어 문구는 [PoE2DB](https://poe2db.tw/kr/)의 한국어 페이지에서 옮겼다(사이트 내용은 CC BY-NC-SA 3.0).
- 고유 아이템의 한글과 영어 이름(`data/unique-names.json`)도 게임 자료이고, [RePoE](https://repoe-fork.github.io/poe2/)가 게임 파일에서 뽑은 목록과 PoE2DB에서 옮겼다.
- 전직 트리(`data/ascendancy-tree.json`)의 칸 위치, 이음줄, 이름, 효과도 게임 자료이고, PoE2DB의 1.0 트리 자료에서 옮겼다.
- 퀘스트 보상(1~4막)과 고유 아이템 효과도 같은 프로젝트의 자료와 대조했다.
- 빌드 내용(`data/builds.json`)은 이 저장소에 올리지 않는다. 내용은 각 빌드의 `guides`에 적힌 공개 가이드를 읽고 새로 정리한 것이다. 원문 문장은 옮기지 않았고, 창의 "도움말" 탭에서 원문을 열 수 있다.

## 보상 고르기의 글자 읽기

- 글자 읽기 엔진은 [Tesseract](https://github.com/tesseract-ocr/tesseract) 5.5(Apache License 2.0)와 [Leptonica](https://github.com/DanBloomberg/leptonica) 1.87이다. NuGet 패키지 [TesseractOCR](https://www.nuget.org/packages/TesseractOCR)(Apache License 2.0, Copyright 2021-2027 Kees van Spelde)에 든 윈도우용 파일을 고치지 않고 함께 넣는다. 그 패키지의 .NET 코드는 쓰지 않는다.
- 글자 인식 자료(`data/ocr/kor.traineddata`, `data/ocr/eng.traineddata`)는 [tessdata_fast](https://github.com/tesseract-ocr/tessdata_fast) 4.1.0(Apache License 2.0)을 그대로 옮겼다. 허가서 전문은 `data/ocr/LICENSE-Apache-2.0.txt`에 있다.
- 유적 보상의 이름과 개수(`data/remnant-rewards.json`)는 게임 자료이고, [PoE2DB](https://poe2db.tw/kr/)의 룬형태 조합 페이지에서 옮겼다(사이트 내용은 CC BY-NC-SA 3.0). 고유 아이템의 부위는 poe.ninja에서 확인했다.

Leptonica의 허가서:

```
/*====================================================================*
 -  Copyright (C) 2001-2020 Leptonica.  All rights reserved.
 -
 -  Redistribution and use in source and binary forms, with or without
 -  modification, are permitted provided that the following conditions
 -  are met:
 -  1. Redistributions of source code must retain the above copyright
 -     notice, this list of conditions and the following disclaimer.
 -  2. Redistributions in binary form must reproduce the above
 -     copyright notice, this list of conditions and the following
 -     disclaimer in the documentation and/or other materials
 -     provided with the distribution.
 -
 -  THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS
 -  ``AS IS'' AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT
 -  LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR
 -  A PARTICULAR PURPOSE ARE DISCLAIMED.  IN NO EVENT SHALL ANY
 -  CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL,
 -  EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO,
 -  PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE, DATA, OR
 -  PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY
 -  OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING
 -  NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 -  SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 *====================================================================*/
```
