# Self test

CPU threads: 4. Timings come from this machine, NOT an i5-3470.

## models/ggml-large-v3-turbo-q5_0.bin
Load time: 3.1s

whisper CPU: (not reported)

llama CPU: (not reported)

### Audio: en-jfk.wav (language setting: auto)
- [english] audio 11.0s, asr 79.1s, translate 5.5s
  - And so, my fellow Americans, ask not what your country can do for you, ask what you can do for your country. Ask what you can do for your country.
  - 所以，我的美國同胞們，不要問你的國家能為你做什麼，而要問你為你的國家能做些什麼。問你為你的國家能做些什麼吧。
### Audio: en-jfk.wav (language setting: en)
- [english] audio 11.0s, asr 27.3s, translate 3.6s
  - And so, my fellow Americans, ask not what your country can do for you, ask what you can do for your country. Ask what you can do for your country.
  - 所以，我的美國同胞們，不要問你的國家能為你做什麼，而要問你為你的國家能做什麼。問你為你的國家能做什麼吧。

### Text translation (check quality by reading)
- en (3.9s)
  - Honestly, I didn't see that coming, but let's roll with it and see where this goes.
  - 說實話，我沒想到這種事會發生，但就順其自然吧，看看這件事會怎麼發展。
- ja (3.0s)
  - いやあ、まさかこんな結果になるとは思わなかったですね。でも、とりあえずやってみましょう。
  - 哎呀，真沒想到會變成這樣啊。不過，先試試看吧。
- ko (2.9s)
  - 솔직히 이렇게 될 줄은 몰랐는데, 일단 한번 해 보죠.
  - 說實話，我之前根本沒想到會變成這樣，不過就先試試看吧。
- th-1 (3.4s)
  - วันนี้เราจะมาสอนทำผัดไทยกันนะคะ สูตรนี้ทำง่ายมาก ใครๆ ก็ทำได้
  - 今天我們就來教大家做泰式炒粉啦。這個做法非常簡單，任何人都能做得到。
- th-2 (2.5s)
  - ไม่เป็นไรครับ เดี๋ยวผมจัดการเอง คุณไปพักก่อนเถอะ
  - 沒關係喔，我會自己處理的。您先回去休息吧。
- th-3 (3.5s)
  - ราคานี้ถือว่าคุ้มมาก แต่ถ้าใครงบน้อยก็รอช่วงลดราคาได้ครับ
  - 這個價格相當劃算，但如果資金有限的朋友，可以等打折期間再購買喔。
- zh-ja-mixed (3.4s)
  - 這個真的很かわいい，我們等一下一起去買吧，でもお金が足りないかも。
  - 這個真的好可愛，我們稍後一起去買吧，不過也許錢不夠呢。
- en-context (2.9s, with context)
  - It crashed again right after the update.
  - 更新完後立刻又發生崩潰。

Engine memory: 2.20 GB
## models/ggml-small-q5_1.bin
Load time: 1.8s

whisper CPU: (not reported)

llama CPU: (not reported)

### Audio: en-jfk.wav (language setting: auto)
- [english] audio 11.0s, asr 13.7s, translate 4.3s
  - And so my fellow Americans, ask not what your country can do for you, ask what you can do for your country.
  - 所以，我的美國同胞們，不要問你的國家能為你做什麼，而要問你為你的國家能做些什麼。
### Audio: en-jfk.wav (language setting: en)
- [english] audio 11.0s, asr 5.6s, translate 2.6s
  - And so my fellow Americans, ask not what your country can do for you, ask what you can do for your country.
  - 所以，我的美國同胞們，不要問你的國家能為你做什麼，而要問你能為你的國家做什麼。

Engine memory: 1.92 GB

Stop test: 4 engines started, 0 still running after stop.

RESULT: PASS
