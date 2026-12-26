"""A small evaluation helper for the AI course."""
from statistics import mean

def evaluate(expected, predicted):
    if len(expected) != len(predicted):
        raise ValueError("Both inputs must have equal length")
    return mean(a == b for a, b in zip(expected, predicted))

if __name__ == "__main__":
    labels = ["cat", "dog", "bird", "cat"]
    predictions = ["cat", "dog", "cat", "cat"]
    print(f"Accuracy: {evaluate(labels, predictions):.1%}")
