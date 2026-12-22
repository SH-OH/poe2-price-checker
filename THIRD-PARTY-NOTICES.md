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
