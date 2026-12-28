# Where the practice techniques come from

Before a conversation the player can choose one technique to practise. This file keeps the origin of each one, so that we can still explain the choice later (report, presentation, questions from the professor).

The techniques themselves are data: `Testing_tesing/Assets/StreamingAssets/Dialog/analysis.xml`, element `<Techniques>`.

Checked on 28 December 2026.

## The eight techniques

| # | Technique | Comes from | How close it is to the source |
|---|---|---|---|
| 1 | Ask open questions | Motivational interviewing (the "O" in OARS) [1]; also in the studies [4] and [5] | Direct |
| 2 | Follow up | Research on question-asking [2] | Direct |
| 3 | Say it back | Motivational interviewing: reflective listening (the "R" in OARS) [1]; also in [4] as demonstrating understanding and in [5] as reflections | Direct |
| 4 | Name the feeling | NURSE statements: Naming [3]; also in [4] as naming emotions | Direct |
| 5 | Take it seriously | NURSE statements: Understanding [3]; also in [4] as validating emotions and in [5] as validation | Close: our version says that the feeling makes sense |
| 6 | Appreciate | Motivational interviewing: affirmations (the "A" in OARS) [1]; NURSE: Respecting [3]; also in [4] as affirming | Direct |
| 7 | Offer, don't advise | Study [4]: unsolicited advice is something to avoid, and its coach allows advice only after asking for permission; [5]: suggestions should be respectful and leave the choice to the other person; NURSE: Supporting [3] | Direct for the advice, close for the offer |
| 8 | Give space | - | Our own choice, from the characters' boundaries in the game. Neither [4] nor [5] has it as a skill; the closest is leaving the choice to the other person in [5] |

## How practising works in the game

A technique is a focus, not a counter to fill. Real people do not repeat back every sentence, so the game does not ask for it either.

- **Moments.** Every few turns the character tells something small from their own life that the technique fits: Marcus still puts out the glass of a guest who has not come for three weeks. These lines are written by us (`<Moment>` in the character's XML, 12 per character), because retold by the model they lost their point. After two good uses the character just talks.
- **Nobody says that it was a moment.** Finding it is part of the exercise. Only after the player has let two of them go by does the small card light up at the next one.
- **Once or twice is enough.** Used in more than half of the lines, most techniques sound like a trick, and the report says so. The two kinds of questions are left out of this rule.
- **The report** shows the moments that went by, with what the character had said, and lets the player try that line again.
- **Trust still counts.** Lily tells the personal things only when she knows the player a little better.

The numbers (first moment, distance, how many are enough, when the card lights up) are attributes of `<Techniques>`.

## The sources

**[1] Motivational interviewing, OARS.** A method for supportive talks. OARS stands for open-ended questions, affirmations, reflective listening and summarizing.
Handout "Strategies of Motivational Interviewing - OARS", University of Connecticut, based on Miller & Rollnick (2002).
<https://health.uconn.edu/sbirtacademy/wp-content/uploads/sites/101/2018/03/MI-OARS-Handout.pdf>

- Open questions need more than a yes or no and let the other person do most of the talking.
- Affirmations have to be sincere and point to something the person really did.
- Reflections check what was meant instead of assuming it. They work better as statements than as questions.

**[2] Follow-up questions.** Huang, K., Yeomans, M., Brooks, A. W., Minson, J., & Gino, F. (2017). "It Doesn't Hurt to Ask: Question-Asking Increases Liking." *Journal of Personality and Social Psychology*, 113(3), 430-452.
<https://www.hks.harvard.edu/centers/cpl/publications/it-doesnt-hurt-ask-question-asking-increases-liking>

- Three studies of live conversations: people who asked more questions, above all follow-up questions, were liked more.
- In speed dating they were more likely to get a second date.
- People do not expect this effect.
- The result was criticised by Kluger & Malloy (2019). The authors answered in the same year and kept their conclusion: <https://pubmed.ncbi.nlm.nih.gov/31714109/>

**[3] NURSE statements.** VitalTalk, "Responding to Emotion: Respecting", training material for doctors. NURSE stands for Naming, Understanding, Respecting, Supporting, Exploring.
<https://www.vitaltalk.org/guides/responding-to-emotion-respecting>

- Naming: say which feeling you notice, a little weaker than it looks.
- Understanding: show that you see their side, without claiming that you understand everything.

**[4] AI role-play study.** "Practicing with Language Models Cultivates Human Empathic Communication" (2026), arXiv 2603.15245.
<https://www.alphaxiv.org/abs/2603.15245>

- 968 people had 2,904 conversations with a language model about realistic troubles. Personal feedback from an AI coach made them better at showing empathy.
- The coach looked at six things. To do: encouraging elaboration, validating emotions, demonstrating understanding. To avoid: advice-giving, self-oriented responding, dismissing emotions.
- 87% of the people believed that they had shown understanding; the judges agreed for 9%.
- The effect was measured in the same kind of exercise, not in real life.

**[5] CARE, practice with feedback for beginning counselors.** Stanford (2025), arXiv 2505.02428.
<https://www.alphaxiv.org/abs/2505.02428>

- 94 beginners talked to simulated patients. With practice and feedback their questions and reflections became better. With practice alone they did not, and their empathy became worse.
- The feedback on a line has three parts: the goal at this point, what could be better, and another way to say it.
- The skills come from Hill's Helping Skills model: questions, reflections, empathy, validation, suggestions, self-disclosure, session management, professionalism. Each one is rated as a strength or as something to improve, so also how well it was done.

## What the studies call our labels

The analyzer has its own names for what it notices (`<Behaviours>` in `analysis.xml`). These are the names in the studies.

| Our label | In study [4] | In study [5] |
|---|---|---|
| open_question, follow_up | Encouraging elaboration | Questions |
| reflects | Demonstrating understanding | Reflections |
| acknowledges_emotion | Validating emotions: naming emotions | Empathy |
| validates | Validating emotions | Validation |
| appreciates | Affirming | - |
| offers_support | Demonstrating availability | - |
| gives_space | - | Close to suggestions that leave the choice to them |
| self_disclosure | - | Self-disclosure |
| unsolicited_advice | Advice-giving | Suggestions, to improve |
| dismissive | Dismissing emotions | - |
| self_centered, one_ups | Self-oriented responding | - |
| empty_comfort | - (reassurance counts as positive there; we are stricter with cliches) | - |

The other labels are ours: remembers, apologises, humor, flirting, hostile, judgmental, pushy_personal, changes_subject, ignores, low_effort, question_barrage, and the ones about gestures and the voice.

Study [4] sorts its labels into four groups: affective (feelings), cognitive (understanding), motivational (encouragement) and misattuned (what gets in the way).

## Left out for now

- **Apologising.** You would have to be rude first to practise it, so it fits "Try that line again" better. Taking responsibility was the most important part of an apology in Lewicki, Polin & Lount (2016), *Negotiation and Conflict Management Research*: <https://news.osu.edu/the-6-elements-of-an-effective-apology-according-to-science/>
- **Sharing about yourself without taking over.** Related to the "support response" and "shift response" of the sociologist Charles Derber: <https://en.wikipedia.org/wiki/Conversational_narcissism>. As a goal it could push players to talk about themselves.
- **Summarising**, the "S" in OARS [1]. The analyzer cannot tell it apart from "Say it back" yet.

## How far we checked

- Read directly: the handout [1], the page of the study [2] (its summary, not the full paper), the NURSE guide [3], and the papers [4] and [5] completely.
- Not read: the book by Miller & Rollnick. Quote the handout, not the book, or look it up first.
