namespace Predict.Keyboard;

/// <summary>
/// 0.12.0 (teacher feedback, D37): what Réglages shows around « Mode entraînement » — pure, so it is unit-tested without
/// WPF (<c>SettingsWindow.SyncTraining</c> applies it). While training is ticked, « Proposer des mots après N lettres » is
/// greyed with « Sans effet en mode entraînement » and « Lire chaque mot après une espace » shows ticked and greyed with
/// « Inclus dans le mode entraînement » (display only: the profile's own values are kept). The training box is disabled
/// when the machine file locks it, or locks « Indicateur d'orthographe » off (no marker wanted: no training either,
/// <see cref="SettingsLayering.TrainingRule"/>). A machine lock keeps its control disabled and shows its locked value whatever
/// training says (owner 2026-12-10: « Lire chaque mot » locked off stays unticked, « Réglé par l'administrateur »).
/// </summary>
internal readonly record struct TrainingControls(bool TrainingEnabled, bool TrainingLockNote, bool MinLettersEnabled, bool MinLettersNote,
                                                 bool SpeakWordsChecked, bool SpeakWordsEnabled, bool SpeakWordsNote)
{
    public static TrainingControls For(bool training, bool speakWords, bool trainingLocked, bool spellingLockedOff,
                                       bool minLettersLocked, bool speakWordsLocked) =>
        new(TrainingEnabled: !trainingLocked && !spellingLockedOff,
            TrainingLockNote: trainingLocked || spellingLockedOff,
            MinLettersEnabled: !training && !minLettersLocked,
            MinLettersNote: training,
            SpeakWordsChecked: speakWordsLocked ? speakWords : KeyboardPolicy.SpeakWords(speakWords, training),
            SpeakWordsEnabled: !training && !speakWordsLocked,
            SpeakWordsNote: training && !speakWordsLocked);
}
