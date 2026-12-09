# Self test

CPU threads: 4. Timings come from this machine, NOT an i5-3470.

## models/ggml-large-v3-turbo-q5_0.bin
Load time: 1.9s

whisper CPU: (not reported)

llama CPU: (not reported)

### Audio: en-jfk.wav (language setting: auto)
- [english] audio 11.0s, asr 90.5s, translate 8.1s
  - And so, my fellow Americans, ask not what your country can do for you, ask what you can do for your country. Ask what you can do for your country.
  - 因此，我的美國同胞們，不要問你的國家能為你做什麼，而要問你能為你的國家做什麼。問你能為你的國家做什麼。
### Audio: en-jfk.wav (language setting: en)
- [english] audio 11.0s, asr 31.8s, translate 2.5s
  - And so, my fellow Americans, ask not what your country can do for you, ask what you can do for your country. Ask what you can do for your country.
  - 因此，美國同胞們，不要問你的國家能為你做什麼，而要問你能為你的國家做什麼。問你能為你的國家做什麼。

### Text translation (check quality by reading)
- en (2.8s)
  - Honestly, I didn't see that coming, but let's roll with it and see where this goes.
  - 說實話，我沒想到會這樣，但就先接受現狀，看看事情會如何發展。
- ja (3.1s)
  - いやあ、まさかこんな結果になるとは思わなかったですね。でも、とりあえずやってみましょう。
  - 哎呀，真沒想到會變成這樣的結果呢。不過，先試著做看看吧。
- ko (3.3s)
  - 솔직히 이렇게 될 줄은 몰랐는데, 일단 한번 해 보죠.
  - 坦白說，我之前並不知道會變成這樣，那麼就試著做一次吧。
- th-1 (3.1s)
  - วันนี้เราจะมาสอนทำผัดไทยกันนะคะ สูตรนี้ทำง่ายมาก ใครๆ ก็ทำได้
  - 今天我們就來教做泰式炒粉吧，這個配方非常簡單，任何人都能做得到。
- th-2 (2.6s)
  - ไม่เป็นไรครับ เดี๋ยวผมจัดการเอง คุณไปพักก่อนเถอะ
  - 沒關係喔，我自己來處理就好，你先回去休息吧。
- th-3 (3.4s)
  - ราคานี้ถือว่าคุ้มมาก แต่ถ้าใครงบน้อยก็รอช่วงลดราคาได้ครับ
  - 這個價格相當劃算，但如果有人預算較少，也可以等折扣期間再購買。
- zh-ja-mixed (2.9s)
  - 這個真的很かわいい，我們等一下一起去買吧，でもお金が足りないかも。
  - 這個真的好可愛，我們等一下一起去買吧，但是也許錢不夠了。
- en-context (6.4s, with context)
  - It crashed again right after the update.
  - 更新後立刻又發生當機。

Engine memory: 2.23 GB
## models/ggml-small-q5_1.bin
Load time: 1.7s

whisper CPU: (not reported)

llama CPU: (not reported)

### Audio: en-jfk.wav (language setting: auto)
- [english] audio 11.0s, asr 15.1s, translate 7.1s
  - And so my fellow Americans, ask not what your country can do for you, ask what you can do for your country.
  - 因此，我的美國同胞們，不要問你的國家能為你做什麼，而要問你能為你的國家做什麼。
### Audio: en-jfk.wav (language setting: en)
- [english] audio 11.0s, asr 7.1s, translate 1.9s
  - And so my fellow Americans, ask not what your country can do for you, ask what you can do for your country.
  - 因此，我的美國同胞們，不要問你的國家能為你做什麼，而要問你能為你的國家做什麼。

Engine memory: 1.93 GB

Stop test: 4 engines started, 0 still running after stop.

RESULT: PASS
