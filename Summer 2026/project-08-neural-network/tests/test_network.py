"""
Checks the maths. The most important test compares the gradients from backpropagation with
gradients measured the slow way: change one weight a tiny bit and see how much the loss moves.

Run: python -m unittest discover tests   (needs only NumPy)
"""

import os
import sys
import tempfile
import unittest

import numpy as np

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
from neuralnet.activations import relu, sigmoid, softmax
from neuralnet.layer import Layer
from neuralnet.loss import cross_entropy_loss
from neuralnet.network import NeuralNetwork


class NetworkTest(unittest.TestCase):
    def setUp(self):
        np.random.seed(1)

    def test_gradients_match_measured_ones(self):
        net = NeuralNetwork([Layer(4, 6, "relu"), Layer(6, 5, "sigmoid"), Layer(5, 3, "softmax")])
        X = np.random.randn(8, 4)
        y = np.eye(3)[np.random.randint(0, 3, 8)]

        net.backward(net.forward(X), y)

        step = 1e-5
        for number, layer in enumerate(net.layers):
            for name, values, gradient in [("W", layer.W, layer.dW), ("b", layer.b, layer.db)]:
                measured = np.zeros_like(values)
                for i in np.ndindex(values.shape):
                    before = values[i]
                    values[i] = before + step
                    up = cross_entropy_loss(net.forward(X), y)
                    values[i] = before - step
                    down = cross_entropy_loss(net.forward(X), y)
                    values[i] = before
                    measured[i] = (up - down) / (2 * step)
                np.testing.assert_allclose(gradient, measured, atol=1e-8, err_msg=f"{name} in layer {number}")

    def test_activations(self):
        np.testing.assert_array_equal(relu(np.array([-2.0, 0.0, 3.0])), [0, 0, 3])
        np.testing.assert_allclose(sigmoid(np.array([-1000.0, 0.0, 1000.0])), [0, 0.5, 1], atol=1e-12)

        # Probabilities: they add up to 1, equal scores share, and big scores don't overflow
        chances = softmax(np.array([[1.0, 1.0, 1.0, 1.0], [1000.0, 0.0, 0.0, 0.0]]))
        np.testing.assert_allclose(chances, [[0.25, 0.25, 0.25, 0.25], [1, 0, 0, 0]], atol=1e-12)

    def test_loss(self):
        y = np.eye(10)[[3, 7]]
        self.assertAlmostEqual(cross_entropy_loss(y, y), 0)  # sure and right
        self.assertAlmostEqual(cross_entropy_loss(np.full((2, 10), 0.1), y), np.log(10))  # pure guessing
        self.assertTrue(30 < cross_entropy_loss(np.eye(10)[[0, 0]], y) < np.inf)  # sure and wrong

    def test_it_learns_xor(self):
        # A single layer can't learn this one, so it shows that the hidden layer is trained too
        X = np.array([[0, 0], [0, 1], [1, 0], [1, 1]], dtype=float)
        y = np.eye(2)[[0, 1, 1, 0]]
        for optimizer in ["_adam_update", "_sgd_update"]:
            net = NeuralNetwork([Layer(2, 16, "relu"), Layer(16, 2, "softmax")], learning_rate=0.05)
            first = cross_entropy_loss(net.forward(X), y)
            for step in range(1, 1001):
                net.backward(net.forward(X), y)
                net._adam_update(step) if optimizer == "_adam_update" else net._sgd_update()
            self.assertEqual(net.evaluate(X, y), 1.0, optimizer)
            self.assertLess(cross_entropy_loss(net.forward(X), y), first / 10, optimizer)

    def test_saved_weights_give_the_same_answers(self):
        X = np.random.randn(5, 4)
        net, copy = [NeuralNetwork([Layer(4, 6, "relu"), Layer(6, 3, "softmax")]) for _ in range(2)]
        with tempfile.TemporaryDirectory() as folder:
            net.save(os.path.join(folder, "weights"))
            copy.load(os.path.join(folder, "weights.npz"))
        np.testing.assert_array_equal(copy.forward(X), net.forward(X))


if __name__ == "__main__":
    unittest.main()
