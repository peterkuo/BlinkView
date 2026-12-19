# How did I write an image viewer without reading a single line of my own code?

**TaiOne, Taiwan. Ghostwritten by AI.** · [繁體中文](STORY.zh-TW.md) · [Back to BlinkView](../README.md)

In the three months I spent on BlinkView, I never read a single line of its code.

I did read this a lot.

> **AI** “Fixed. All tests passed.”
>
> **Me** “Still happens.”

## I paid good money for this PC. Why the hell am I waiting for a photo?

Fast CPU, fancy graphics card, plenty of RAM, fast SSD. I bought the lot. I hit the right arrow. No photo. I open Task Manager. Everyone seems to be taking the afternoon off.

I’ve just flipped through twenty photos in a row. Is it too much to ask that while I’m looking at number 20, you get 21 ready? And hang on to 19. I go back a lot.

Then I built my own viewer. Guess what happened when I went back a page.

The text in my PDF went blurry again. Plenty of memory free, but the high-resolution tiles were limited to one eighth of the cache budget.

“Why one eighth? Is that a GPU limit? Something in a library?”

Turns out we’d made that rule up ourselves. Here’s what I wanted. **Use fewer resources for the same speed. Make me wait less on the same hardware.** Get ahead while the computer’s idle and back off when it’s busy.

## I treated AI like a wishing well

Until then, all I’d ever done with AI was chat. For my first go at AI coding, I picked something I use every day. I’m a little picky. I had plenty of wishes.

Let me hit `Z` to see one photo, then hit it again to get back to the same spot in the grid, at the same zoom. If a comic page is twenty screens tall, what good is remembering the page number? Remember the panel I was reading. And how often do I have to retype the same few passwords?

All I wanted was a viewer I’d enjoy using. I got hooked. I kept upgrading my subscription.

Turns out you really do have to put money in a wishing well. This one takes tokens.

## Who knew there was so much to looking at a picture?

I had no idea developing a RAW file could take so long. I could already see the photo! Then AI explained that I might be looking at the camera’s embedded JPEG preview.

A photographer comes home with 3,000 shots and zooms in to check focus on the eyes. Do they get to wait 3,000 times?

I started out showing AI what I wanted. Pretty soon it was showing me around the world of sensors, demosaicing, color management and GPU processing. Every so often I had to interrupt. “Hang on. How does everyone else do it? Is there a library? Have you checked the research? Let’s not reinvent the wheel again.”

## Three months of in-app purchases in *Run Your Own Software Company*

I even got to play boss. I’d hand out an assignment at bedtime.

> You’ve got 20% of this week’s token budget. Make flipping through RAW photos a little faster. Figure it out. Don’t bother me until morning.

Then I’d go to bed.

“A little faster” turned out to be the most expensive thing I could say. Some nights AI tried everything and got nowhere. Other mornings I’d wake up and, damn, it really was faster.

Occasionally I had to call my employee back in.

> “You’ve only used 3%. Why did you stop again?”

## Well, AI’s pretty confident about it

I love using BlinkView. Of course I do. I got to specify every last detail.

How does it stack up against viewers that have had ten or twenty years to get good? Honestly, I couldn’t tell you how close I got. I’m one guy. Where am I going to get all those graphics cards, cameras and monitors to test?

If it’s slow on your machine, the colors look off, something feels awkward or another viewer does it better, I’d love to hear about it. Tell me which keys you pressed, too. You might have stumbled on the very sequence we missed all night.

## I thought putting things in a ZIP would be easy

I like my software in one ZIP. Unpack it, run it, done.

Then AI started explaining licenses, redistribution terms, how to provide source code… I just wanted to make a ZIP.

The GitHub build includes six official plug-ins and NVIDIA acceleration. Some formats may still need extra codecs or the Visual C++ runtime. [Here’s what you might need.](../README.md#before-you-start)

## SumatraPDF saved me time again

After all that work, would I like to get something back? Of course. But building something for the sheer fun of it and giving it away feels great. The minute I take someone’s money, I feel a lot more responsible.

I love SumatraPDF. It’s saved me a lot of time over the years. In [a 2023 retrospective](https://blog.kowalczyk.info/article/2f72237a4230410a888acbfce3dc0864/lessons-learned-from-15-years-of-sumatrapdf-an-open-source-windows-app.html), its developer said Patreon and PayPal donations together were bringing in a little over US$100 a month at the time.

I took a moment to admire that magnificent figure.

This time SumatraPDF saved me the trouble of researching how to get rich writing software.

## I used AI to build an image viewer that doesn’t need it

Everyone’s talking about AI. If you’ve never used it, you might be thinking, “So what? How come I can’t tell the difference in the software I use every day?”

Open a folder packed with photos in BlinkView. Hold down the right arrow for a few dozen shots. Then hit the left arrow twice.

If you catch yourself thinking, “Hey, that was quick,” you’ve just felt the difference AI made.

While you’re looking at number 20, BlinkView gets 21 ready on your PC and tries to keep 19 handy. AI and I went through quite a few versions just so you could change your mind and go back without waiting.

You don’t need an AI account, a subscription or the faintest idea what a prompt is. **By the time you start flipping through photos, AI has already clocked out.**

The tokens? I already burned through those for you. 😂

## One minute times 10,000 people

I’m impressed that AI can solve hard math problems. The problem I run into more often is figuring out where the hell I was in my comic.

You put up with little annoyances for a decade and forget they could be fixed. Now someone with an idea, a bit of spare time and a stubborn streak can fuss over one of those details until it feels right, then share the result with the world.

I use Everything to find files and SumatraPDF to read documents. Strangers wrote the libraries that got BlinkView off the ground. I’ve been enjoying other people’s work for years. With AI I’m more aware of that than ever. This time I get to contribute something too.

I’d love for someone to look at BlinkView and think, “If he can get AI to indulge all those little quirks, maybe I can finally fix that one thing I gripe about every day.”

I actually did the math. Save one person a minute a day for 240 days and that’s four hours a year. For 10,000 people, that’s 40,000 hours.

Now imagine the whole world using it.

That’s how I got hooked on paying for tokens to build something I’d give away for free.

**I get to nitpick. We all get some time back.** That’s what I’d like to give the world.

## Technical support, time permitting

AI even put BlinkView on GitHub and helps me run the repo. Stuck downloading it or getting it to run? Give your AI [the project link](https://github.com/peterkuo/BlinkView). Ask it what it thinks of BlinkView, what it would have cost to build before AI, and how much a copy might sell for.

Worried about malware? Let your AI nitpick mine by reviewing the source. Check the download’s hash and run a virus scan, too. If AI assures you everything’s fine, remember the exchange at the top of this page.

I spent three months telling it it was too slow and making it work nights. I have no idea if AI has advanced to the point of holding a grudge. 😂

Bug reports are welcome. I’ll look when I can. You do have one advantage over me, though. **You own the computer the bug happens on.** Your AI might have it fixed before I even reply. If it does, please share. I might be the next person to benefit.

Want to build your own viewer? [Here’s a three-month head start.](../README.md#build-your-own) AI even ghostwrote this long-winded story. All I did was run my mouth.

## One last thing the boss noticed

At first, all I wanted was for the computer to wait for me.

After three months of encouragement from AI, I was starting to think the whole world was waiting for me.

Hang on. I’m the boss. Why is my employee giving *me* the motivational speeches? **Did I just get played by my own AI?**

Well, I’ve finally hit my limit on buying tokens. **I can’t afford to feed this thing anymore, so I’m putting it up for adoption.**

BlinkView is free and I don’t take donations. If you like it, tell a friend, leave a star or try [my other projects with AI](https://github.com/peterkuo?tab=repositories). If you end up a little fonder of Taiwan, even better.

— **TaiOne**

[Back to BlinkView and the download](../README.md) · [繁體中文](STORY.zh-TW.md)
