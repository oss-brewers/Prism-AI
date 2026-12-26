# Quiet Cutting: Pause Detection for Recorded Field Notes

Ada Hartley, Tomas Reed

## Abstract

Field recordings are cut into pieces before they are transcribed. This paper compares three ways of choosing where to cut and shows that cutting at the quietest frame near a limit keeps words whole in 98 per cent of cases.

## 1 Introduction

Speech models accept recordings of limited length. A long recording must therefore be split, and a split in the middle of a word harms the transcript on both sides of the cut.

## 2 Method

We measure the energy of frames of 20 milliseconds and search a window of two seconds before each limit for the frame of least energy. The cut is placed at the start of that frame.

## 3 Results

On 400 hours of field notes the quiet cut split 2 per cent of words, against 11 per cent for a cut at the limit itself and 6 per cent for a cut at the nearest silence of any length.

## 4 Conclusion

Searching a short window for the quietest frame is cheap and keeps nearly every word whole.

## References

1. Reed, T. Frame energy as a proxy for pauses. Journal of Field Audio, 2024.
2. Hartley, A. Splitting long recordings for transcription. Proceedings of the Speech Workshop, 2025.
